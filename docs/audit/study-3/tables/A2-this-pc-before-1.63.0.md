| action | 10 emp | 50 emp | 100 emp | 200 emp | requests @50 | requests @200 | growth 50→200 |
|---|---:|---:|---:|---:|---:|---:|---|
| services start (database open + checks) | 0.16 | 0.17 | 0.15 | 0.15 | 8 | 8 | flat (x0.9) |
| main window (shell) shown | 0.34 | 0.41 | 0.41 | 0.76 | 1315 | 1696 | in step (x1.9 for x4) |
| open: dashboard | 0.02 | 0.08 | 0.26 | 0.77 | 189 | 7423 | FASTER than headcount (x9.8 for x4) |
| open: employee list | 0.12 | 0.14 | 0.14 | 0.21 | 768 | 1152 | flat (x1.5) |
| open: attendance (this month + today) | 0.17 | 0.49 | 1.09 | 2.30 | 361 | 204 | FASTER than headcount (x4.7 for x4) |
| open: leave | 0.32 | 0.44 | 0.61 | 0.96 | 85 | 85 | in step (x2.2 for x4) |
| open: advances & loans | 0.28 | 0.59 | 0.74 | 1.10 | 772 | 3049 | in step (x1.9 for x4) |
| open: advances follow-up | 0.12 | 0.19 | 0.20 | 0.33 | 135 | 526 | in step (x1.8 for x4) |
| open: payroll | 0.12 | 0.17 | 0.19 | 0.23 | 88 | 98 | flat (x1.3) |
| open: archive | 0.15 | 0.37 | 0.57 | 1.07 | 600 | 2197 | in step (x2.9 for x4) |
| open: reports | 0.18 | 0.24 | 0.30 | 0.33 | 98 | 237 | flat (x1.4) |
| open: CNAS declarations | 0.17 | 0.26 | 0.30 | 0.43 | 208 | 508 | in step (x1.7 for x4) |
| open: ATS/DRT | 0.26 | 0.30 | 0.35 | 0.40 | 55 | 55 | flat (x1.3) |
| open: contracts | 0.23 | 0.34 | 0.35 | 0.39 | 73 | 223 | flat (x1.1) |
| open: certificates | 0.10 | 0.27 | 0.24 | 0.30 | 42 | 98 | flat (x1.1) |
| open: evaluation | 0.10 | 0.14 | 0.13 | 0.20 | 36 | 36 | flat (x1.4) |
| open: training | 0.13 | 0.14 | 0.14 | 0.14 | 25 | 25 | too small to matter |
| open: equipment | 0.13 | 0.26 | 0.23 | 0.30 | 69 | 219 | flat (x1.2) |
| open: recruitment | 0.04 | 0.09 | 0.07 | 0.09 | 18 | 18 | too small to matter |
| open: settings | 0.08 | 0.10 | 0.11 | 0.09 | 32 | 32 | too small to matter |
| open: companies | 0.05 | 0.06 | 0.06 | 0.07 | 16 | 16 | too small to matter |
| search employee by name (typed letter by letter: B,BE,BEN,BENA) | FROZE | FROZE | FROZE | FROZE |  |  | froze |
| open one employee's card | 0.27 | 0.27 | 0.34 | 0.30 | 92 | 95 | flat (x1.1) |
| attendance: switch to another month (November) | 0.01 | 0.04 | 0.10 | 0.13 | 4 | 4 | too small to matter |
| attendance: save one day (one employee absent today) | 0.01 | 0.02 | 0.02 | 0.01 | 8 | 8 | too small to matter |
| payroll: open the « whole month » window (plan of December) | 0.16 | 0.58 | 1.15 | 2.22 | 1863 | 7871 | in step (x3.8 for x4) |
| payroll: run the whole month for everyone (December) | 0.36 | 1.68 | 3.75 | 7.79 | 7595 | 29994 | FASTER than headcount (x4.6 for x4) |
| open one payslip (archive « › »: data + PDF) | 0.15 | 0.17 | 0.15 | 0.15 | 6 | 6 | flat (x0.9) |
| print one payslip to PDF (Arabic) | 0.16 | 0.20 | 0.17 | 0.17 | 6 | 6 | flat (x0.8) |
| batch printing: all payslips of November in one PDF | 0.28 | 0.68 | 1.27 | 2.42 | 309 | 1173 | in step (x3.6 for x4) |
| report: headcount | 0.12 | 0.28 | 0.20 | 0.30 | 53 | 192 | flat (x1.1) |
| report: turnover | 0.10 | 0.10 | 0.10 | 0.15 | 3 | 3 | flat (x1.6) |
| report: personnel_register | 0.13 | 0.23 | 0.23 | 0.32 | 54 | 226 | flat (x1.4) |
| report: attendance | 0.10 | 0.23 | 0.19 | 0.26 | 56 | 195 | flat (x1.1) |
| report: leave_liability | 0.10 | 0.14 | 0.16 | 0.31 | 71 | 221 | in step (x2.3 for x4) |
| report: loans | 0.10 | 0.18 | 0.19 | 0.35 | 246 | 983 | in step (x1.9 for x4) |
| report: training | 0.07 | 0.08 | 0.08 | 0.09 | 9 | 9 | too small to matter |
| report: training_expiry | 0.03 | 0.02 | 0.03 | 0.03 | 9 | 9 | too small to matter |
| report: training_cost | 0.12 | 0.13 | 0.15 | 0.18 | 58 | 252 | flat (x1.4) |
| report: assets | 0.08 | 0.21 | 0.16 | 0.23 | 53 | 203 | flat (x1.1) |
| report: asset_holders | 0.07 | 0.15 | 0.16 | 0.17 | 78 | 303 | flat (x1.1) |
| report: evaluations | 0.08 | 0.16 | 0.14 | 0.16 | 7 | 7 | flat (x1.0) |
| report: recruitment | 0.03 | 0.03 | 0.04 | 0.04 | 3 | 3 | too small to matter |
| report: without_contract | 0.04 | 0.04 | 0.05 | 0.07 | 8 | 8 | too small to matter |
| report: das_cacobatph | 0.08 | 0.14 | 0.14 | 0.13 | 4 | 4 | too small to matter |
| report: dac_cacobatph | 0.10 | 0.14 | 0.15 | 0.18 | 4 | 4 | flat (x1.3) |
| declaration: CNAS readiness check (2026) | 0.03 | 0.04 | 0.04 | 0.08 | 43 | 43 | too small to matter |
| declaration: DAC Q4 (Oct-Nov-Dec) | 0.01 | 0.01 | 0.02 | 0.02 | 15 | 15 | too small to matter |
| declaration: DAC November (month) | 0.00 | 0.00 | 0.01 | 0.01 | 9 | 9 | too small to matter |
| declaration: CNAS movements Q4 | 0.01 | 0.05 | 0.07 | 0.14 | 103 | 403 | too small to matter |
| declaration: DAS annual 2026 (data + check) | 0.05 | 0.08 | 0.10 | 0.18 | 126 | 126 | in step (x2.4 for x4) |
| declaration: ATS/DRT 12-month grid for one employee | 0.02 | 0.03 | 0.03 | 0.06 | 40 | 40 | too small to matter |
| declaration: IRG & CNAS month totals (G50 paper) | 0.01 | 0.02 | 0.04 | 0.06 | 112 | 390 | too small to matter |
| close the month (November: journal + totals + payment lists) | 0.31 | 0.36 | 0.45 | 0.62 | 335 | 1169 | in step (x1.7 for x4) |
| livre de paie, whole year 2026 | 0.03 | 0.10 | 0.22 | 0.38 | 666 | 2583 | in step (x3.7 for x4) |
| add one new employee (form → save) | 0.21 | 0.24 | 0.19 | 0.27 | 12 | 12 | flat (x1.1) |
| import 50 employees from Excel (read + preview + import) | 0.24 | 0.25 | 0.21 | 0.28 | 408 | 408 | flat (x1.1) |
