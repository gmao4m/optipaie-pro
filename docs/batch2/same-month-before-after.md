# Batch two — a customer updates and changes nothing (same month, 1.46.0 vs new build)

Two identical copies of the real database (copied from `%AppData%\OptiPaie DZ\optipaie.db`; the live file was only copied).
On copy A the shipped **1.46.0** program ran « Traiter tout le mois » for **11/2026**; on copy B the **new build** program ran the same month. No prime configured, no hours entered.

| Employee | 1.46.0 brut | new brut | 1.46.0 CNAS | new CNAS | 1.46.0 IRG | new IRG | 1.46.0 **net** | new **net** | days | lines | identical |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|---|
| BENALI Karim | 95000 | 95000 | 8550.00 | 8550.00 | 15835.00 | 15835.00 | 70615.00 | 70615.00 | 30 / 30 | 1 / 1 | yes |
| HAMADI Sofiane | 98000 | 98000 | 8820.00 | 8820.00 | 16654.00 | 16654.00 | 72526.00 | 72526.00 | 30 / 30 | 1 / 1 | yes |
| ZEROUAL Nadia | 90000 | 90000 | 8100.00 | 8100.00 | 14470.00 | 14470.00 | 67430.00 | 67430.00 | 30 / 30 | 1 / 1 | yes |
| MEZIANE Yacine | 92000 | 92000 | 8280.00 | 8280.00 | 15016.00 | 15016.00 | 68704.00 | 68704.00 | 30 / 30 | 1 / 1 | yes |
| BOUDIAF Rachid | 42000 | 42000 | 3780.00 | 3780.00 | 2690.60 | 2690.60 | 35529.40 | 35529.40 | 30 / 30 | 1 / 1 | yes |
| KADDOUR Amine | 40000 | 40000 | 3600.00 | 3600.00 | 2272.00 | 2272.00 | 19128.00 | 19128.00 | 30 / 30 | 2 / 2 | yes |
| SAADI Farid | 48000 | 48000 | 4320.00 | 4320.00 | 4093.60 | 4093.60 | 39586.40 | 39586.40 | 30 / 30 | 1 / 1 | yes |
| HADDAD Bilal | 39000 | 39000 | 3510.00 | 3510.00 | 2137.62 | 2137.62 | 33352.38 | 33352.38 | 30 / 30 | 1 / 1 | yes |
| CHERIF Mourad | 43000 | 43000 | 3870.00 | 3870.00 | 2899.90 | 2899.90 | 36230.10 | 36230.10 | 30 / 30 | 1 / 1 | yes |
| TOUATI Lila | 55000 | 55000 | 4950.00 | 4950.00 | 5813.50 | 5813.50 | 44236.50 | 44236.50 | 30 / 30 | 1 / 1 | yes |
| BELKACEM Sabrina | 52000 | 52000 | 4680.00 | 4680.00 | 5076.40 | 5076.40 | 42243.60 | 42243.60 | 30 / 30 | 1 / 1 | yes |
| FERHAT Yasmine | 47000 | 47000 | 4230.00 | 4230.00 | 3847.90 | 3847.90 | 38922.10 | 38922.10 | 30 / 30 | 1 / 1 | yes |
| AMRANI Salima | 58000.0 | 58000.0 | 5220.00 | 5220.00 | 6550.60 | 6550.60 | 36229.40 | 36229.40 | 29.0 / 29.0 | 2 / 2 | yes |
| GHERBI Karima | 48000 | 48000 | 4320.00 | 4320.00 | 4093.60 | 4093.60 | 39586.40 | 39586.40 | 30 / 30 | 1 / 1 | yes |
| LOUNICI Djamel | 41000 | 41000 | 3690.00 | 3690.00 | 2481.30 | 2481.30 | 34828.70 | 34828.70 | 30 / 30 | 1 / 1 | yes |
| REBAI Hafida | 38000 | 38000 | 3420.00 | 3420.00 | 1914.27 | 1914.27 | 32665.73 | 32665.73 | 30 / 30 | 1 / 1 | yes |
| BOUZID Walid | 72000 | 72000 | 6480.00 | 6480.00 | 9990.40 | 9990.40 | 55529.60 | 55529.60 | 30 / 30 | 1 / 1 | yes |
| SLIMANI Ryad | 68000 | 68000 | 6120.00 | 6120.00 | 9007.60 | 9007.60 | 52872.40 | 52872.40 | 30 / 30 | 1 / 1 | yes |

Payslips: 1.46.0 **18**, new build **18**. Total net: 1.46.0 **820215.71**, new build **820215.71**.
Compared per payslip: brut, cotisable, CNAS (employee and employer), taxable, IRG gross, abatement, IRG, net, worked days, worked hours, rates used, the IRG/CNAS flag, the status — and every line (label, type, base, rate, quantity, unit price, amount, CNAS/IRG flags, order).

**Payslips that differ: 0 of 18.**

## Both totals, 11/2026

| | 1.46.0 | new build | equal |
|---|---:|---:|---|
| Payslips | 18 | 18 | yes |
| Brut | 1066000.00 | 1066000.00 | yes |
| Cotisable | 1066000.00 | 1066000.00 | yes |
| CNAS salarié | 95940.00 | 95940.00 | yes |
| CNAS employeur | 277160.00 | 277160.00 | yes |
| Imposable | 970060.00 | 970060.00 | yes |
| IRG | 124844.29 | 124844.29 | yes |
| Net à payer | 820215.71 | 820215.71 | yes |

## The payslips already saved before the run

22 saved payslips (26 lines) in the source copy, compared on every column the source has (1.46.0's own migration 0046 adds `WorkableDays`): unchanged in both copies after the run — payslips **yes**, lines **yes**. None was recalculated.

## Every other table

38 other tables compared between the two copies after the run, every column except clock timestamps (`…Utc`) and the row-version counter: all identical. (The loan instalment the month took is recorded identically by both builds.)

Schema version after the run: 1.46.0 copy **46**, new-build copy **46** (batch two adds no migration).
