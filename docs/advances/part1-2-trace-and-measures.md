# Advances and loans: where the work stands (stopped by the usage limit)

**Date:** 1 December 2026. Nothing is committed. The code changes below are **not built and not tested yet**.

## Part 1: the path of one advance, traced (1.48.0 as shipped)

- **Save.** `LoanEditViewModel.cs:159` calls `LoanService.Save` (`LoanService.cs:41-117` in 1.48.0).
  - It writes **one row in `Loans`**: EmployeeId, Type, Status, Principal, MonthlyInstallment, StartYear, StartMonth, Reason, CreatedAtUtc (`LoanRepository.cs:85-101`).
  - Nothing else is written. No history record exists.
- **How the run decides an advance belongs to this month.** `BatchPayrollService.BuildRequest` (`:263-295`) asks `LoanService.GetMonthlyDeduction` (`:415-450`).
  - A loan is due when it is active, the month is on or after its first month, and the balance is above zero.
  - The amount is the smaller of the instalment and the balance.
  - A month already recorded repeats its recorded amount, **including a month repaid by hand**.
- **The payslip line.** The amount becomes a payslip line, « Retenue sur avance » or « Remboursement prêt ». The engine calculates the payslip and `PayrollService.Persist` (`:437-440`) writes the line to `PayrollDetails`. The payslip is committed at `:454`.
- **When the balance goes down.** Only after that commit, in a **second, separate transaction**:
  - `BatchPayrollService.Run` (`:170-181`) or `PayrollViewModel` (`:708`) calls `RecordPayrollDeductionsByKind`;
  - that call inserts a `LoanRepayments` row.
  - The balance is then computed as the amount granted minus the live repayment rows.
- **What prevents a double take:**
  - a second payslip for the same person and month is refused (`PayrollService.cs:409-418`);
  - there is one live repayment per loan and month (unique index in `0012_Loans.sql`, and the check at `LoanService.cs:576`);
  - deleting a payslip undoes its repayment in the same transaction (`PayslipRevisionService.cs:238`).

**In six lines:**
1. Yes, an advance reaches the payslip automatically: the next month's run withholds it without anyone typing it.
2. The user sees it on the payslip as « Retenue sur avance » and on the loans screen as « Reste dû ».
3. Running the same month twice does not take it twice: the second run is refused.
4. Deleting a payslip gives the money back to the loan, and the next run takes it once.
5. A month repaid by hand is still withheld on the payslip, and an instalment removed from the loan screen is taken again later.
6. An advance larger than the net blocks the whole payslip: the employee is not paid at all.

## Part 2: the twelve scenarios, measured on fresh sandboxes of 1.48.0

Scenarios 1–3 were run in December on screen. Scenarios 2 and 4–12 were run over October to December through the program's services. Raw logs are in the session scratchpad (`adv/work/scenarios-148.txt`, `s11-148.txt`, `extras-148.txt`).

| # | Scenario | Measured | Verdict |
|---|---|---|---|
| 1 | Advance created, month run | HADDAD: before 10 000; line « Retenue sur avance 10 000 »; net 23 352,38; after 0, settled | OK |
| 2 | Same month run twice | Second run: 0 succeeded, all refused (« Une paie existe déjà »); balance unchanged | Money OK; screen shows « Échoués 20 » in red, and nothing before the run says the month was already issued |
| 3 | Payslip deleted, then regenerated | Delete: balance back to 10 000. Regenerate: 10 000 taken once (new payslip #21) | OK |
| 4 | Advance created after the month was run | Flagged late (1). The next month (November) took the 12 000 once | OK |
| 5 | Advance 60 000 against a net of 44 236,50 | **Payslip refused all three months: « le net est négatif ». TOUATI not paid at all and missing from the bank list** | **DEFECT** |
| 6 | Loan 3 × 10 000 | October, November and December each took 10 000; settled | OK |
| 7 | Two advances in the same month | 5 000 + 7 000, both taken, but printed as **one line of 12 000** | Partial |
| 8 | Absent the whole month, advance due | Days 10/31, gross 13 225,81, advance 8 000 taken, net 4 035,49, no warning | No warning |
| 9 | Leaver with 30 000 unpaid | The loan stays at 30 000 forever. The end-of-service paper (leave settlement 56 666,67) shows no loan | **DEFECT** |
| 10 | Loan deleted after one deduction | Loan gone and its 10 000 repayment record soft-deleted; the October payslip still shows 10 000 withheld | **DEFECT** (money taken, no record) |
| 11 | Payslip vs livre de paie vs payment lists | Equal to the dinar for every employee, all 3 months | OK |
| 12 | Edit after the month was closed | The October payslip and its 10 000 record are unchanged; the edit applied from November (4 000) | OK. A delete is not protected (see 10) |
| A | Repaid in cash by hand, then that month's payslip | MEZIANE paid 10 000 in cash; December's payslip **also withheld 10 000**; the loan still shows 10 000 owed | **DOUBLE TAKE** |
| B | « Supprimer ce remboursement » on a payslip deduction | FERHAT: the loan shows 10 000 owed after the payslips took 30 000; January would take a 4th instalment | **DOUBLE TAKE** |
| C | Crash between the payslip and the loan record | Two separate transactions (Persist commit, then recording) | Risk, by code |

**On-screen advance entry:** 9 clicks and 10 characters, about 22 s. Study 2's figure of ~9 was an estimate; this one was counted on screen.

## Part 3/4: code written so far (NOT built, NOT tested)

- **New files:**
  - `Core/Enums/LoanMovementKind.cs`
  - `Core/Entities/LoanMovement.cs`
  - `Core/Payroll/LoanLedgerMath.cs`
  - `Core/Dtos/LoanLedgerDtos.cs`
  - `Core/Interfaces/Services/IPayrollLoanRecorder.cs`
  - `Data/Sql/Migrations/0048_LoanLedger.sql`: an append-only ledger, with existing loans and repayments taken over.
- **LoanService rewritten:**
  - the balance is computed from the ledger;
  - a month repaid by hand is not withheld again;
  - a payslip deduction cannot be removed from the loan screen;
  - a loan with money already recovered cannot be deleted;
  - cancelling writes off the rest, with a record;
  - postponed amounts are carried to the next month;
  - new methods: schedule, payslip lines and `CheckCompany` (the dinar proof).
- **PayrollService:**
  - the payslip and its loan record are saved in one transaction (`LoanRecorder`);
  - **the cap:** the deduction is reduced so the net never goes below 0, with a notice.
- **Wiring and display:**
  - wired in `Desktop/Composition/CompositionRoot.cs`;
  - payslip « Prêts et avances » box (instalment n/N, withheld, postponed, still owed);
  - payroll plan: deductions and projected net per employee, with the cap and below-SNMG flags;
  - FR/AR labels added;
  - demo removal plan updated.

## Left to do

1. Loan dialog: the sentence before saving. The patch failed and was not applied.
2. Employee profile: total, deducted, remaining, next month and schedule.
3. End-of-service document: show the unpaid balance.
4. Printable outstanding report: check and adjust.
5. Build both suites, then fix and add tests (cap, cash month, remove/delete refusals, crash rollback, migration).
6. Re-run the 12 scenarios on the new build.
7. Three-month proof: GRANTED = DEDUCTED + REMAINING to the dinar.
8. The 22 reference payslips' hash (must stay a350e988…).
9. Compare the same month on two copies.
10. Write the final report, then commit locally.
