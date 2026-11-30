# Upgrade on a copy of the real v45 database — before / after

Source: a frozen copy of `%AppData%\OptiPaie DZ\optipaie.db` (the live file was only copied, never opened by the program). The copy was upgraded by the program's own start-up path (pre-migration backup, then migration 0046).

Schema version: before **45** → after **46**.

| Table | Rows before | Rows after | Original columns compared | Identical | New columns (all NULL?) |
|---|---:|---:|---:|---|---|
| AppSettings | 23 | 23 | 4 | yes |  |
| ArchiveDocuments | 0 | 0 | 7 | yes |  |
| AssetAssignments | 5 | 5 | 10 | yes |  |
| Assets | 6 | 6 | 14 | yes |  |
| AttendanceRecords | 500 | 500 | 14 | yes | NightHours (0 non-null) |
| AuditLog | 33 | 33 | 10 | yes |  |
| BackupRecords | 3 | 3 | 7 | yes |  |
| BehaviorLogs | 1 | 1 | 8 | yes |  |
| CandidateAttachments | 0 | 0 | 8 | yes |  |
| Candidates | 0 | 0 | 20 | yes |  |
| Companies | 3 | 3 | 27 | yes |  |
| CompanyWorkCalendar | 0 | 0 | 13 | yes | OvertimePercent (0 non-null), NightOvertimePercent (0 non-null), RestDayPercent (0 non-null), HolidayPercent (0 non-null), MonthlyHours (0 non-null) |
| Departments | 5 | 5 | 7 | yes |  |
| EmployeeElements | 0 | 0 | 9 | yes | Mode (0 non-null), StartMonth (0 non-null), EndMonth (0 non-null), UpdatedAtUtc (0 non-null) |
| Employees | 21 | 21 | 36 | yes |  |
| EmploymentContracts | 21 | 21 | 17 | yes |  |
| EvalCriteria | 5 | 5 | 10 | yes |  |
| EvalPeriods | 1 | 1 | 10 | yes |  |
| EvalTemplates | 1 | 1 | 11 | yes |  |
| EvaluationScores | 0 | 0 | 14 | yes |  |
| Evaluations | 0 | 0 | 14 | yes |  |
| Holidays | 0 | 0 | 7 | yes |  |
| Interviews | 0 | 0 | 9 | yes |  |
| JobPostings | 0 | 0 | 17 | yes |  |
| Languages | 2 | 2 | 6 | yes |  |
| LeaveRequests | 5 | 5 | 16 | yes |  |
| LeaveTypes | 12 | 12 | 15 | yes |  |
| LegalParameters | 3 | 3 | 7 | yes |  |
| LicenseModules | 1 | 1 | 2 | yes |  |
| LicenseState | 1 | 1 | 14 | **NO** |  |
| LoanRepayments | 15 | 15 | 9 | yes |  |
| Loans | 4 | 4 | 14 | yes |  |
| PayrollDetails | 26 | 26 | 15 | yes |  |
| PayrollElements | 21 | 21 | 30 | yes | ProrateWithDays (0 non-null) |
| PayrollRuns | 3 | 3 | 8 | yes |  |
| Payslips | 22 | 22 | 25 | yes | WorkableDays (0 non-null) |
| SchemaMigrations | 45 | 46 | 3 | **NO** |  |
| TrainingParticipants | 7 | 7 | 9 | yes |  |
| TrainingSessions | 2 | 2 | 14 | yes |  |
| TrialState | 1 | 1 | 3 | yes |  |
| Users | 1 | 1 | 12 | yes |  |
| WorkCertificates | 6 | 6 | 10 | yes |  |

New tables: none

## Money columns, value by value (SHA-256 of every value in row order)

| Column | Before | After | |
|---|---|---|---|
| EmployeeElements.Amount | 4f53cda18c2baa0c | 4f53cda18c2baa0c | = |
| EmployeeElements.Rate | 4f53cda18c2baa0c | 4f53cda18c2baa0c | = |
| EmployeeElements.Quantity | 4f53cda18c2baa0c | 4f53cda18c2baa0c | = |
| EmployeeElements.UnitPrice | 4f53cda18c2baa0c | 4f53cda18c2baa0c | = |
| Employees.BaseSalary | e5a8c164aba94b2e | e5a8c164aba94b2e | = |
| PayrollDetails.Base | 77b40ad076852264 | 77b40ad076852264 | = |
| PayrollDetails.Rate | 77b40ad076852264 | 77b40ad076852264 | = |
| PayrollDetails.Quantity | 77b40ad076852264 | 77b40ad076852264 | = |
| PayrollDetails.UnitPrice | 77b40ad076852264 | 77b40ad076852264 | = |
| PayrollDetails.Amount | 130d461e5c13c4c0 | 130d461e5c13c4c0 | = |
| PayrollElements.DefaultAmount | 7e4b38c1ff2192df | 7e4b38c1ff2192df | = |
| PayrollElements.DefaultRate | 7e4b38c1ff2192df | 7e4b38c1ff2192df | = |
| PayrollElements.DefaultQuantity | 8e9b557a00d5f772 | 8e9b557a00d5f772 | = |
| PayrollElements.DefaultUnitPrice | 8e9b557a00d5f772 | 8e9b557a00d5f772 | = |
| PayrollElements.ExemptionCeiling | 7e4b38c1ff2192df | 7e4b38c1ff2192df | = |
| PayrollElements.CnasPercent | a7c94913a1c8f48d | a7c94913a1c8f48d | = |
| PayrollElements.IrgPercent | a7c94913a1c8f48d | a7c94913a1c8f48d | = |
| Payslips.SalaireBrut | aec422ef2caf129a | aec422ef2caf129a | = |
| Payslips.BaseCotisable | 450ab233e76ea281 | 450ab233e76ea281 | = |
| Payslips.CnasEmployee | 08dbf8d4cc62940e | 08dbf8d4cc62940e | = |
| Payslips.CnasEmployer | d353f5f270da673e | d353f5f270da673e | = |
| Payslips.BaseImposable | 2d731c8ff7ed73ef | 2d731c8ff7ed73ef | = |
| Payslips.IrgBrut | cb077a8e8ab60c1d | cb077a8e8ab60c1d | = |
| Payslips.Abattement | a5d03077eb732d73 | a5d03077eb732d73 | = |
| Payslips.Irg | b77d97b229846655 | b77d97b229846655 | = |
| Payslips.NetSalaire | c8baf3d590cb528c | c8baf3d590cb528c | = |
| Payslips.CnasEmployeeRateUsed | 8edbdbc14ad657eb | 8edbdbc14ad657eb | = |
| Payslips.CnasEmployerRateUsed | bf90cbb499c4e851 | bf90cbb499c4e851 | = |
| Payslips.WorkedDays | 4092363d11a00020 | 4092363d11a00020 | = |
| Payslips.WorkedHours | 66aaf9934c857d67 | 66aaf9934c857d67 | = |

## The 22 payslips, figure by figure

| Payslip | Brut | CNAS | IRG | Net | Worked days | after: identical? | after: WorkableDays |
|---|---:|---:|---:|---:|---:|---|---|
| #1 | 0 | 0.00 | 0 | 0.00 | 4 | yes | None |
| #2 | 60000 | 5400.00 | 7042.00 | 37558.00 | 31 | yes | None |
| #3 | 52000 | 4680.00 | 5076.40 | 42243.60 | 31 | yes | None |
| #4 | 95000 | 8550.00 | 15835.00 | 70615.00 | 31 | yes | None |
| #5 | 42000 | 3780.00 | 2690.60 | 35529.40 | 31 | yes | None |
| #6 | 72000 | 6480.00 | 9990.40 | 35529.60 | 31 | yes | None |
| #7 | 43000 | 3870.00 | 2899.90 | 36230.10 | 31 | yes | None |
| #8 | 47000 | 4230.00 | 3847.90 | 38922.10 | 31 | yes | None |
| #9 | 48000 | 4320.00 | 4093.60 | 39586.40 | 31 | yes | None |
| #10 | 39000 | 3510.00 | 2137.62 | 33352.38 | 31 | yes | None |
| #11 | 98000 | 8820.00 | 16654.00 | 72526.00 | 31 | yes | None |
| #12 | 40000 | 3600.00 | 2272.00 | 19128.00 | 31 | yes | None |
| #13 | 41000 | 3690.00 | 2481.30 | 34828.70 | 31 | yes | None |
| #14 | 65000 | 5850.00 | 8270.50 | 50879.50 | 31 | yes | None |
| #15 | 92000 | 8280.00 | 15016.00 | 68704.00 | 31 | yes | None |
| #16 | 50000 | 4500.00 | 4585.00 | 40915.00 | 31 | yes | None |
| #17 | 38000 | 3420.00 | 1914.27 | 32665.73 | 31 | yes | None |
| #18 | 48000 | 4320.00 | 4093.60 | 39586.40 | 31 | yes | None |
| #19 | 68000 | 6120.00 | 9007.60 | 52872.40 | 31 | yes | None |
| #20 | 55000 | 4950.00 | 5813.50 | 44236.50 | 31 | yes | None |
| #21 | 90000 | 8100.00 | 14470.00 | 67430.00 | 31 | yes | None |
| #22 | 30000 | 0.00 | 0 | 30000.00 | 31 | yes | None |

**Tables whose original data changed: 2.**

### The two tables marked "NO", explained

- **SchemaMigrations** — one row added: `(46, 0046_StandingPayAndHours)`. Expected: that is the migration itself.
- **LicenseState** — only `LastSeenUtc` changed (2026-11-27 16:10 → 2026-11-30 02:06). The program writes this "last seen" stamp every time it opens a database (the anti-clock-tampering floor shipped in 1.45.3). It comes from opening the copy, not from the migration, and holds no money.

Every other original column of every table — every payslip, every payslip line, every salary, loan, contract and element — is identical, row by row. The new columns are all empty (NULL) on existing rows, which means "behave exactly as before". A pre-migration backup was written automatically first: `Backups/pre-migration-v45-….db`.
