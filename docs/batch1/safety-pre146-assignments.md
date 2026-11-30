
---

# Safety proof — a database that already has element assignments written before 1.46

Two identical copies of the real database (copied from `%AppData%\OptiPaie DZ\optipaie.db`; the live file was only copied).
On copy A the shipped **1.45.3** program ran « Traiter tout le mois » for **11/2026**; on copy B the **1.46** program ran the same month. Before the run, six assignments were written into both copies exactly as version 1.45 writes them (v45 table, no Mode column): Prime de Responsabilité 5 000 and 7 500, Prime de Transport 3 000 and 2 500, IEP 4 200, and a Prime de Risque with an empty amount. Copy B was then upgraded to v46 by the 1.46 program itself.

| Employee | 1.45.3 brut | 1.46 brut | 1.45.3 CNAS | 1.46 CNAS | 1.45.3 IRG | 1.46 IRG | 1.45.3 **net** | 1.46 **net** | days | lines | identical |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|---|
| BENALI Karim | 100000 | 100000 | 9000.00 | 9000.00 | 17200.00 | 17200.00 | 73800.00 | 73800.00 | 30 / 30 | 2 / 2 | yes |
| HAMADI Sofiane | 105500 | 105500 | 9495.00 | 9495.00 | 18700.00 | 18700.00 | 77305.00 | 77305.00 | 30 / 30 | 2 / 2 | yes |
| ZEROUAL Nadia | 93000 | 93000 | 8100.00 | 8100.00 | 14470.00 | 14470.00 | 70430.00 | 70430.00 | 30 / 30 | 2 / 2 | yes |
| MEZIANE Yacine | 92000 | 92000 | 8280.00 | 8280.00 | 15016.00 | 15016.00 | 68704.00 | 68704.00 | 30 / 30 | 2 / 2 | yes |
| BOUDIAF Rachid | 46200 | 46200 | 4158.00 | 4158.00 | 3650.80 | 3650.80 | 38391.20 | 38391.20 | 30 / 30 | 2 / 2 | yes |
| KADDOUR Amine | 42500 | 42500 | 3600.00 | 3600.00 | 2272.00 | 2272.00 | 21628.00 | 21628.00 | 30 / 30 | 3 / 3 | yes |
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

Payslips: 1.45.3 **18**, 1.46 **18**. Total net: 1.45.3 **836541.51**, 1.46 **836541.51**.
Compared per payslip: brut, cotisable, CNAS (employee and employer), taxable, IRG gross, abatement, IRG, net, worked days, worked hours, rates used, the IRG/CNAS flag, the status — and every line (label, type, base, rate, quantity, unit price, amount, CNAS/IRG flags, order).

**Payslips that differ: 0 of 18.**
