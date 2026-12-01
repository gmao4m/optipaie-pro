# Batch three — a customer updates and changes nothing (same month, 1.47.0 vs new build)

Two identical copies of the real database (copied from `%AppData%\OptiPaie DZ\optipaie.db`; the live file was only copied).
On copy A the shipped **1.47.0** program ran « Traiter tout le mois » for **06/2026**; on copy B the **new build** program ran the same month. No prime configured, no hours entered.

| Employee | 1.47.0 brut | new brut | 1.47.0 CNAS | new CNAS | 1.47.0 IRG | new IRG | 1.47.0 **net** | new **net** | days | lines | identical |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|---|
| MOHAMED ABDO | 0 | 0 | 0.00 | 0.00 | 0 | 0 | 0.00 | 0.00 | 4 / 4 | 1 / 1 | yes |
| BENALI Karim | 95000 | 95000 | 8550.00 | 8550.00 | 15835.00 | 15835.00 | 70615.00 | 70615.00 | 30.0 / 30.0 | 1 / 1 | yes |
| HAMADI Sofiane | 94733.33 | 94733.33 | 8526.00 | 8526.00 | 15760.00 | 15760.00 | 70447.33 | 70447.33 | 29.0 / 29.0 | 1 / 1 | yes |
| ZEROUAL Nadia | 84000.0 | 84000.0 | 7560.00 | 7560.00 | 12938.80 | 12938.80 | 63501.20 | 63501.20 | 28.0 / 28.0 | 1 / 1 | yes |
| MEZIANE Yacine | 85866.67 | 85866.67 | 7728.00 | 7728.00 | 13395.10 | 13395.10 | 64743.57 | 64743.57 | 28.0 / 28.0 | 1 / 1 | yes |
| BOUDIAF Rachid | 39200.0 | 39200.0 | 3528.00 | 3528.00 | 2162.46 | 2162.46 | 33509.54 | 33509.54 | 28.0 / 28.0 | 1 / 1 | yes |
| KADDOUR Amine | 37333.33 | 37333.33 | 3360.00 | 3360.00 | 1688.14 | 1688.14 | 32285.19 | 32285.19 | 28.0 / 28.0 | 1 / 1 | yes |
| SAADI Farid | 46400.0 | 46400.0 | 4176.00 | 4176.00 | 3699.40 | 3699.40 | 38524.60 | 38524.60 | 29.0 / 29.0 | 1 / 1 | yes |
| HADDAD Bilal | 39000 | 39000 | 3510.00 | 3510.00 | 2137.62 | 2137.62 | 33352.38 | 33352.38 | 30.0 / 30.0 | 1 / 1 | yes |
| CHERIF Mourad | 41566.67 | 41566.67 | 3741.00 | 3741.00 | 2598.60 | 2598.60 | 35227.07 | 35227.07 | 29.0 / 29.0 | 1 / 1 | yes |
| TOUATI Lila | 49500.0 | 49500.0 | 4455.00 | 4455.00 | 4460.80 | 4460.80 | 40584.20 | 40584.20 | 27.0 / 27.0 | 1 / 1 | yes |
| BELKACEM Sabrina | 46800.0 | 46800.0 | 4212.00 | 4212.00 | 3796.60 | 3796.60 | 38791.40 | 38791.40 | 27.0 / 27.0 | 1 / 1 | yes |
| FERHAT Yasmine | 43866.67 | 43866.67 | 3948.00 | 3948.00 | 3079.30 | 3079.30 | 36839.37 | 36839.37 | 28.0 / 28.0 | 1 / 1 | yes |
| AMRANI Salima | 60000 | 60000 | 5400.00 | 5400.00 | 7042.00 | 7042.00 | 37558.00 | 37558.00 | 30.0 / 30.0 | 2 / 2 | yes |
| GHERBI Karima | 46400.0 | 46400.0 | 4176.00 | 4176.00 | 3699.40 | 3699.40 | 38524.60 | 38524.60 | 29.0 / 29.0 | 1 / 1 | yes |
| LOUNICI Djamel | 38266.67 | 38266.67 | 3444.00 | 3444.00 | 2003.24 | 2003.24 | 32819.43 | 32819.43 | 28.0 / 28.0 | 1 / 1 | yes |
| REBAI Hafida | 35466.67 | 35466.67 | 3192.00 | 3192.00 | 1057.94 | 1057.94 | 31216.73 | 31216.73 | 28.0 / 28.0 | 1 / 1 | yes |
| BOUZID Walid | 67200.0 | 67200.0 | 6048.00 | 6048.00 | 8810.50 | 8810.50 | 32341.50 | 32341.50 | 28.0 / 28.0 | 2 / 2 | yes |
| SLIMANI Ryad | 63466.67 | 63466.67 | 5712.00 | 5712.00 | 7892.50 | 7892.50 | 49862.17 | 49862.17 | 28.0 / 28.0 | 1 / 1 | yes |

Payslips: 1.47.0 **19**, new build **19**. Total net: 1.47.0 **780743.28**, new build **780743.28**.
Compared per payslip: brut, cotisable, CNAS (employee and employer), taxable, IRG gross, abatement, IRG, net, worked days, worked hours, rates used, the IRG/CNAS flag, the status — and every line (label, type, base, rate, quantity, unit price, amount, CNAS/IRG flags, order).

**Payslips that differ: 0 of 19.**
