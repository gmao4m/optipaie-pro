## Speed on this PC: v1.65.0 (published) and 1.66.0, 3 runs each, in turn

| action | v1.65.0 s | 1.66.0 s | requests | verdict |
|---|---:|---:|---|---|
| main window (shell) shown | 0.28 | 0.25 | 776 -> 776 | ok |
| open: dashboard | 0.04 | 0.05 | 748 -> 748 | ok |
| open: employee list | 0.13 | 0.13 | 20 -> 20 | ok |
| search employee by name (typed letter by letter: B,BE,BEN,BENA) | 0.20 | 0.20 | 0 -> 0 | ok |
| open: attendance (this month + today) | 0.15 | 0.14 | 24 -> 24 | ok |
| open: leave | 0.31 | 0.30 | 85 -> 85 | ok |
| open: advances & loans | 0.28 | 0.28 | 32 -> 32 | ok |
| open: archive | 0.17 | 0.14 | 54 -> 54 | ok |
| open: reports | 0.29 | 0.29 | 146 -> 146 | ok |
| open: CNAS declarations | 0.31 | 0.27 | 309 -> 309 | ok |
| open one employee's card | 0.27 | 0.26 | 107 -> 107 | ok |
| attendance: save one day (one employee absent today) | 0.03 | 0.02 | 8 -> 8 | ok |
| payroll: open the « whole month » window (plan of December) | 0.48 | 0.49 | 1805 -> 1805 | ok |
| payroll: run the whole month for everyone (December) | 1.60 | 1.64 | 6081 -> 6081 | ok |
| open one payslip (archive « › »: data + PDF) | 0.19 | 0.15 | 6 -> 6 | ok |
| batch printing: all payslips of November in one PDF | 1.00 | 1.12 | 602 -> 602 | ok |
| close the month (November: journal + totals + payment lists) | 0.38 | 0.36 | 329 -> 329 | ok |
| livre de paie, whole year 2026 | 0.10 | 0.09 | 138 -> 138 | ok |
| add one new employee (form → save) | 0.21 | 0.20 | 12 -> 12 | ok |
| import 50 employees from Excel (read + preview + import) | 0.26 | 0.20 | 408 -> 408 | ok |
| **all together** | **6.67** | **6.54** | | |

**Nothing is slower than v1.65.0 on this PC.**
