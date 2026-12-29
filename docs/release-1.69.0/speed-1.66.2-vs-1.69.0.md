## Speed on this PC: v1.66.2 (published) and 1.69.0, 3 runs each, in turn

| action | v1.66.2 s | 1.69.0 s | requests | verdict |
|---|---:|---:|---|---|
| main window (shell) shown | 0.45 | 0.44 | 780 -> 780 | ok |
| open: dashboard | 0.05 | 0.05 | 752 -> 752 | ok |
| open: employee list | 0.11 | 0.14 | 22 -> 28 | ok |
| search employee by name (typed letter by letter: B,BE,BEN,BENA) | 0.20 | 0.28 | 0 -> 0 | ok |
| open: attendance (this month + today) | 0.16 | 0.18 | 26 -> 29 | ok |
| open: leave | 0.32 | 0.41 | 87 -> 87 | ok |
| open: advances & loans | 0.32 | 0.39 | 34 -> 34 | ok |
| open: archive | 0.13 | 0.14 | 56 -> 56 | ok |
| open: reports | 0.26 | 0.29 | 148 -> 148 | ok |
| open: CNAS declarations | 0.28 | 0.31 | 311 -> 311 | ok |
| open one employee's card | 0.32 | 0.31 | 107 -> 111 | ok |
| attendance: save one day (one employee absent today) | 0.02 | 0.03 | 8 -> 8 | ok |
| payroll: open the « whole month » window (plan of December) | 0.61 | 0.54 | 1805 -> 1819 | ok |
| payroll: run the whole month for everyone (December) | 1.65 | 1.75 | 6081 -> 6192 | ok |
| open one payslip (archive « › »: data + PDF) | 0.17 | 0.18 | 6 -> 6 | ok |
| batch printing: all payslips of November in one PDF | 1.16 | 1.41 | 602 -> 602 | ok |
| close the month (November: journal + totals + payment lists) | 0.38 | 0.39 | 329 -> 329 | ok |
| livre de paie, whole year 2026 | 0.09 | 0.15 | 138 -> 138 | ok |
| add one new employee (form → save) | 0.27 | 0.22 | 12 -> 12 | ok |
| import 50 employees from Excel (read + preview + import) | 0.34 | 0.26 | 411 -> 411 | ok |
| **all together** | **7.30** | **7.86** | | |

**Nothing is slower than v1.66.2 on this PC.**
