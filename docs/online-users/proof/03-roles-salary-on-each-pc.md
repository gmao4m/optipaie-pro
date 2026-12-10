OptiPaie PRO 1.61.0 (published build, demo data of the office copy) — what an online user's PC holds, per role. 2026-12-10 19:32
Source: a copy of a real database, every pay amount replaced by a unique marker. 189 markers searched (Employees.BaseSalary, EmploymentContracts.BaseSalary, EmployeeElements.Amount, EmployeeElements.UnitPrice, PayrollDetails.Amount, PayrollDetails.Base, PayrollDetails.UnitPrice, Payslips.SalaireBrut, Payslips.BaseCotisable, Payslips.BaseImposable, Payslips.IrgBrut, Payslips.NetSalaire, PayrollElements.DefaultAmount, PayrollElements.DefaultUnitPrice).

== Administrateur (file 729088 bytes, free pages 0)
   opens: dashboard, companies, employees, payroll, cnas, attestations, contracts, attendance, leave, loans, loansreport, ats, performance, training, assets, work_certificate, archive, reports, settings
   pay amounts, cell by cell: Employees.BaseSalary=31, Payslips.SalaireBrut=22, Payslips.BaseCotisable=22, Payslips.BaseImposable=22, Payslips.IrgBrut=22, Payslips.NetSalaire=22, PayrollDetails.Amount=27, EmploymentContracts.BaseSalary=21
   pay amounts found as text in the file bytes: 189 of 189 (9700031.37 9700062.37 9700093.37 9700124.37 9700155.37 9700186.37 9700217.37 9700248.37 9700279.37 9700310.37 9700341.37 9700372.37)
   advance/loan amounts, cell by cell: Loans.Principal=5, Loans.MonthlyInstallment=5, LoanRepayments.Amount=17, TrainingSessions.Cost=1, AuditLog.NewValue=2, LoanMovements.Amount=23, LoanMovements.BalanceAfter=5

== RH (file 729088 bytes, free pages 0)
   opens: dashboard, employees, payroll, attestations, contracts, attendance, leave, loans, loansreport, ats, performance, training, assets, work_certificate, archive, reports
   pay amounts, cell by cell: Employees.BaseSalary=31, Payslips.SalaireBrut=22, Payslips.BaseCotisable=22, Payslips.BaseImposable=22, Payslips.IrgBrut=22, Payslips.NetSalaire=22, PayrollDetails.Amount=27, EmploymentContracts.BaseSalary=21
   pay amounts found as text in the file bytes: 189 of 189 (9700031.37 9700062.37 9700093.37 9700124.37 9700155.37 9700186.37 9700217.37 9700248.37 9700279.37 9700310.37 9700341.37 9700372.37)
   advance/loan amounts, cell by cell: Loans.Principal=5, Loans.MonthlyInstallment=5, LoanRepayments.Amount=17, TrainingSessions.Cost=1, AuditLog.NewValue=2, LoanMovements.Amount=23, LoanMovements.BalanceAfter=5

== Paie (file 700416 bytes, free pages 0)
   opens: dashboard, employees, payroll, cnas, attestations, contracts, attendance, leave, loans, loansreport, work_certificate, archive, reports
   pay amounts, cell by cell: Employees.BaseSalary=31, Payslips.SalaireBrut=22, Payslips.BaseCotisable=22, Payslips.BaseImposable=22, Payslips.IrgBrut=22, Payslips.NetSalaire=22, PayrollDetails.Amount=27, EmploymentContracts.BaseSalary=21
   pay amounts found as text in the file bytes: 189 of 189 (9700031.37 9700062.37 9700093.37 9700124.37 9700155.37 9700186.37 9700217.37 9700248.37 9700279.37 9700310.37 9700341.37 9700372.37)
   advance/loan amounts, cell by cell: Loans.Principal=5, Loans.MonthlyInstallment=5, LoanRepayments.Amount=17, AuditLog.NewValue=2, LoanMovements.Amount=23, LoanMovements.BalanceAfter=5

== Comptable (file 700416 bytes, free pages 0)
   opens: dashboard, employees, payroll, cnas, attestations, contracts, attendance, leave, loans, loansreport, training, assets, work_certificate, archive, reports
   pay amounts, cell by cell: Employees.BaseSalary=31, Payslips.SalaireBrut=22, Payslips.BaseCotisable=22, Payslips.BaseImposable=22, Payslips.IrgBrut=22, Payslips.NetSalaire=22, PayrollDetails.Amount=27, EmploymentContracts.BaseSalary=21
   pay amounts found as text in the file bytes: 189 of 189 (9700031.37 9700062.37 9700093.37 9700124.37 9700155.37 9700186.37 9700217.37 9700248.37 9700279.37 9700310.37 9700341.37 9700372.37)
   advance/loan amounts, cell by cell: Loans.Principal=5, Loans.MonthlyInstallment=5, LoanRepayments.Amount=17, TrainingSessions.Cost=1, AuditLog.NewValue=2, LoanMovements.Amount=23, LoanMovements.BalanceAfter=5

== Lecture seule (file 729088 bytes, free pages 0)
   opens: dashboard, employees, attestations, contracts, attendance, leave, loans, loansreport, ats, performance, training, assets, work_certificate, archive, reports
   pay amounts, cell by cell: none
   pay amounts found as text in the file bytes: 0 of 189
   advance/loan amounts, cell by cell: Loans.Principal=5, Loans.MonthlyInstallment=5, LoanRepayments.Amount=17, TrainingSessions.Cost=1, LoanMovements.Amount=23, LoanMovements.BalanceAfter=5

| Role | Sections it opens | Pay amounts on its PC | Advance/loan amounts on its PC |
|---|---|---|---|
| Administrateur | dashboard, companies, employees, payroll, cnas, attestations, contracts, attendance, leave, loans, loansreport, ats, performance, training, assets, work_certificate, archive, reports, settings | YES | YES |
| RH | dashboard, employees, payroll, attestations, contracts, attendance, leave, loans, loansreport, ats, performance, training, assets, work_certificate, archive, reports | YES | YES |
| Paie | dashboard, employees, payroll, cnas, attestations, contracts, attendance, leave, loans, loansreport, work_certificate, archive, reports | YES | YES |
| Comptable | dashboard, employees, payroll, cnas, attestations, contracts, attendance, leave, loans, loansreport, training, assets, work_certificate, archive, reports | YES | YES |
| Lecture seule | dashboard, employees, attestations, contracts, attendance, leave, loans, loansreport, ats, performance, training, assets, work_certificate, archive, reports | NO | YES |
