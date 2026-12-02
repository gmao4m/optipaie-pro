# Advances and loans: the fix, measured

**It built. Nothing was reverted.**
- The half-applied tree failed to build with 3 errors (one wrong property name, used in three places). I fixed that.
- The tree now builds with 0 errors and 5 warnings. The code before my changes also gives 5 warnings: the same two, in `LicenseForm.cs` and `PayslipReport.cs`. So there are no new warnings.

**Tests on the final code:**

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Main | **2 030** | **0** | 0 |
| Screens (UI) | **29** | **0** | 1 (`Bmp_IsNormalised_WhenTheFormatIsAvailable`, depends on the machine) |

- The main suite was 2 019 passed, 0 failed before my changes. It now has 11 more tests (`LoanLedgerTests`).
- 7 existing tests were changed. Each one checked a behaviour you asked me to remove, or counted migrations up to 0047; it is listed under « Tests changed » below.

**Date:** 2 December 2026. Local commit only, nothing pushed.

Parts 1 and 2 (the trace and the 1.48.0 measurements) are kept unchanged in `part1-2-trace-and-measures.md`.

---

## The seven defects fixed

1. **An advance larger than the net blocked the whole payslip.**
   - **Before:** the employee was not paid and not on the bank list.
   - **Now:** the payslip is issued. The deduction stops at what the net allows, and the rest is carried to the next month. The carry is printed on the payslip, shown in the schedule, and announced in the run's message.
2. **A month repaid in cash was withheld again on that month's payslip.**
   - **Now:** a month repaid by hand asks nothing of the payslip.
3. **« Supprimer ce remboursement » on a payslip deduction brought the instalment back, so it was taken twice.**
   - **Now:** refused, with the reason in words. A payslip deduction is undone only by correcting or deleting its payslip.
4. **Deleting a loan erased the record of money already taken.**
   - **Now:** a loan with anything recovered cannot be deleted. The message says to suspend or cancel it instead.
5. **A leaver's unpaid balance stayed open forever and was on no paper.**
   - **Now:** the end-of-service document lists it and takes it from the end-of-service amount. The loan is closed there:
     - « Soldés » when the end-of-service amount covers it;
     - closed with the rest named as owed outside payroll when it does not.
   - Printing that document again writes nothing new.
6. **The payslip and its loan record were saved in two separate steps.**
   - **Before:** a crash between them left money withheld with no loan record.
   - **Now:** they are saved together or not at all.
7. **Two advances in one month printed as one line.**
   - **Now:** each advance or loan has its own payslip line, with its own instalment number and balance.

### Also done

- **No silent refusal.**
  - A month already issued is said in words in the plan, before the run. The user is asked whether to keep those payslips or redo them; redoing gives the loan deductions back first, then takes them once.
  - Every payslip not made is named on the result screen with its reason in French or Arabic, and the reasons are counted.
- **Before saving an advance or loan**, the dialog says in one sentence which payroll month takes it, how much, and the employee's net that month after it. For a loan it shows the whole schedule month by month.
- **The employee profile** shows, for each loan: granted, withheld, remaining, next deduction month and the schedule.
- **The payroll plan**, before the run button, shows every deduction this month will take, by employee, with the projected net beside it. It flags any net capped or below the SNMG.
- **The payslip** has a « Prêts et avances » box: type, instalment n/N, withheld, carried, still owed.
- **A ledger, not a loose number.** Every movement is recorded (granted, deducted, carried, reversed, adjusted, cancelled, settled, repaid by hand, taken at exit), with its date, payroll period, amount and payslip. The balance is computed from it.
- **Existing loans are carried over by the migration.** On a copy of your real database, all 4 loans keep exactly the balance they had before. Amounts are not printed here because the repository is public.

---

## The twelve scenarios on the new build

**Where they were run:**
- **On screen:** scenarios 1 and 2 (the advance created in the dialog, the December run, and the re-run with its question answered « Non » then « Oui »).
- **Through the program's services:** scenario 3, and scenarios 4–12 over October, November and December 2026. These used the same script as the 1.48.0 measurement, on a fresh copy of the new build. Payslip deletion uses the service because the Archive's « ⋯ » menu does not open through accessibility while the window is in the background.

**Results.** « before » and « after » are the loan balance in DA.

| # | Scenario | Before | Payslip line | Net | After | 1.48.0 | New |
|---|---|---|---|---|---|---|---|
| 1 | Advance HADDAD, December run (on screen) | 10 000 | Retenue sur avance 10 000 (1/1 · reste 0) | 23 352,38 | 0, settled | pass | **pass** |
| 2 | Same month run again (on screen) | 0 | Unchanged; on « Oui » redone: 10 000 given back, then taken once | 23 352,38 | 0 | money pass, « Échoués 20 » with no sentence | **pass**. Plan says « déjà émis ». « Non » → « Rien à traiter… ». « Oui » → every loan given back once, then taken once |
| 3 | HADDAD payslip deleted, then regenerated | 0 → 10 000 after delete | Retenue sur avance 10 000 | 23 352,38 | 0 | pass | **pass** |
| 4 | Advance SAADI created after October was run | 12 000 (flagged late) | November: Retenue sur avance 12 000 | 27 586,40 | 0 | pass | **pass** |
| 5 | Advance TOUATI 60 000, net about 44 236 | 60 000 | October: 44 236,50, reporté 15 763,50. November: 15 763,50 | October 0,00 (named « net nul — rien à verser » on the payment screen). November 24 820,70 (on the bank list) | 15 763,50 → 0 | **FAIL** (unpaid 3 months, not on the bank list) | **pass** |
| 6 | Loan FERHAT 3 × 10 000 | 30 000 | October, November, December: 10 000 each (1/3, 2/3, 3/3) | 28 922,10 · 27 882,53 · 28 922,10 | 20 000 → 10 000 → 0 | pass | **pass** |
| 7 | Two advances GHERBI, 5 000 + 7 000 | 5 000 + 7 000 | **Two lines**: 5 000 and 7 000, each 1/1 · reste 0 | 27 586,40 | 0 and 0 | **FAIL** (one line of 12 000) | **pass** |
| 8 | LOUNICI absent the whole month, advance 8 000 | 8 000 | Retenue sur avance 8 000 | 4 035,49 (10 days of 31) | 0 | pass, no warning | **pass**; the plan flags any net below the SNMG before the run |
| 9 | SLIMANI leaves with 30 000 unpaid | 30 000 | October 10 000; end-of-service document: 30 000 taken from 56 666,67 | Net of the end-of-service amount 26 666,67 | 0, settled | **FAIL** (open forever, on no paper) | **pass**. Reprint writes nothing |
| 10 | Loan MEDJANI deleted after one deduction | 20 000 | Deletion refused, with the reason | 40 879,50 (October, unchanged) | 20 000, record kept | **FAIL** (record erased) | **pass** |
| 11 | Payslip vs livre de paie vs payment lists | — | — | Equal to the dinar for every employee, 3 months, 0 differing | — | pass | **pass** |
| 12 | Advance CHERIF edited after October closed | 10 000 | October 10 000 unchanged; November 4 000; December 4 000 | 26 230,10 · 30 221,73 · 32 230,10 | 2 000 | pass | **pass** |

Score:
- The seven that passed on 1.48.0 still pass: 1, 2, 3, 4, 6, 11 and 12.
- The five that failed now pass: 5, 7, 9, 10, and the double takes below.
- Scenario 2's missing sentence is fixed, and 8 now has its warning in the plan.

**The two double takes found in Part 2:**

| Case | 1.48.0 | New build |
|---|---|---|
| MEZIANE pays 10 000 cash for December, then the December payslip | Payslip withholds 10 000 again; the loan still says 10 000 owed | Payslip withholds nothing (net 68 704,00); 10 000 owed, as it should be |
| « Supprimer ce remboursement » on FERHAT's October payslip deduction | Balance back to 10 000; January would take a 4th instalment | Refused, with the reason; balance 0; January asks 0 |

**The demo company's own data.** In 1.48.0, the demo's cash months (AMRANI October, BOUZID October and November) were withheld again when those months were run. In the new build they are not.

**The advance task on screen** (Prêts → Nouveau prêt → employee, type, amount, instalment → Enregistrer):
- 9 clicks and 10 typed characters, about 22 seconds by the studies' rule.
- One more second to read the new sentence.
- It was 9 clicks in 1.48.0 too, counted on screen in Part 2. Study 2's « ~9 » was an estimate made from the screen layout, not a measurement.

Logs: `logs/scenarios-new-build.txt`, `logs/extras-new-build.txt` and `logs/s1-s3-new-build.txt`. The 1.48.0 measurements are in the matching `*-1.48.0.txt` files.

**One note on the 1.48.0 log.** In `scenarios-1.48.0.txt`, the « DIFFERS » lines come from my comparison script, which matched employees by a field that was empty. They are not differences in the program. The corrected comparison is `s11-1.48.0.txt`, with 0 differing.

---

## The money invariant

**The setup:**
- A separate company of 10 employees, 6 advances and 4 loans, over October, November and December 2026.
- Included:
  - a re-run of October;
  - a payslip deleted then regenerated (INDIA, November);
  - the whole of December redone;
  - a cap (BRAVO, 60 000 against about 34 000 of net: 25 872,00 carried);
  - a cash repayment (HOTEL);
  - a cash repayment deleted and entered again;
  - a refused removal of a payslip deduction;
  - an advance created after its month was run;
  - a leaver closed on the end-of-service document (GOLF).

**At the end of December:**

| | DA |
|---|---|
| Total granted | 225 000 |
| Total deducted (payslips 195 000 + cash 10 000 + end of service 20 000) | 225 000 |
| Total remaining | 0 |
| Written off | 0 |
| **Granted − deducted − remaining − written off** | **0,00** |

**At the end of November**, while money was still owed:

| | DA |
|---|---|
| Total granted | 225 000 |
| Total deducted (payslips 167 500 + cash 10 000 + end of service 20 000) | 197 500 |
| Total remaining | 27 500 |
| **Granted − deducted − remaining** | **0,00** |

**Payslips against the loan records:** the recovery lines on the company's live payslips total 195 000. The deductions recorded on the loans total 195 000. The difference is 0,00.

It closes to the dinar. Log: `logs/invariant-three-months.txt`.

---

## The 22 reference payslips

- **The copy:** a copy of your database, taken while your program was running. It reads 22 payslips with integrity « ok »; the live file was only read.
- **The result:** the recompute dump hashes to **a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04**, the same hash as before.
  - The dump is byte-identical to `recompute-batch3.txt`.
  - « stored vs recomputed » is byte-identical too: 21 of 22 match. The one exception, payslip #1 (« employé introuvable »), was already there before.
- **No payslip changed.**

---

## The same month on two copies

- **The setup:** one fresh 1.48.0 demo database, copied twice. December was run with 1.48.0 on one copy and with the new build on the other.
- **The result:**
  - 20 payslips on each;
  - net total 893 338,81 on each;
  - 0 differing lines, including the demo loans of AMRANI, BOUZID and KADDOUR.
- Logs: `logs/same-month-1.48.0.txt` and `logs/same-month-new-build.txt`.

---

## The crash test

- **The method:** the payroll process was killed (forced end, nothing saved on the way out) at a random moment during a run of 20 payslips, each with an advance. Every trial started from a fresh copy of the same database. After each kill I looked for payslip deductions with no loan record.
- **1.48.0:** trial 1 was killed with 14 payslips saved, and 1 of them had money withheld and no loan record. That is the defect: the payslip was saved, the loan record was not yet. The other gap in that line is BOUZID's cash month, double-taken by 1.48.0 in every run.
- **New build:** killed mid-run 5 times (10, 15, 16, 17 and 17 payslips saved). **0** deductions without a loan record, and the database integrity check passed every time.
- **The same thing in a test:** the test suite also forces a failure while the loan record is being written. No payslip is saved, nothing is withheld, and the month then runs normally.
- Log: `logs/crash-test.txt`.

---

## Tests changed (behaviour you asked to change)

| Test | Before | Now |
|---|---|---|
| `Run_IsIdempotent_ReRunningReportsAlreadyPaid_NotADuplicate` | Expected a re-run to show the employee as « failed » | Expects « kept, déjà émis » with its code and sentence |
| `Delete_RemovesTheLoanAndItsRepayments` | Expected a loan already deducted to be deleted with its history | Renamed `Delete_AfterADeduction_IsRefused_ANewLoanCanBeDeleted` |
| `RemoveRepayment_ReopensASettledLoan` | Expected a payslip deduction to be removable | Renamed `RemoveRepayment_ByHand_ReopensASettledLoan_OnAPayslip_IsRefused`: a hand repayment can be removed, a payslip deduction cannot |
| `LoanLifecycle_IsAudited` | Deleted a loan after a hand repayment | Removes the hand repayment first, then deletes; deletion still audited |
| `PrePermissionUpgradeTests` (2 tests) and `RealPreUpdateDatabase_MigratesToCurrentSchema_WithNoLoss` | Counted migrations up to 0047 | Count up to 0048 |

---

## What is still not right

- **A capped month pays a net of 0.** The cap stops the net at 0 dinar, never below. TOUATI's October payslip is issued at 0,00 and he is named on the payment screen, not on the bank transfer list. November pays him 24 820,70. The plan warns before the run (« net insuffisant », « net sous le SNMG »). If you want a minimum the deduction must leave the worker, that is a business rule for you to set; I did not invent one.
- **Arabic word order on the end-of-service paper.** Every line that mixes French and Arabic prints the Arabic words in the wrong order. This was already true of the existing lines (« Employé », « Date de sortie »…), and the new loan lines use the same helper. The Arabic payslip box and lines read correctly.
- **The month-run window's card « Prêts » means "ready".** Next to loans (« prêts »), that word reads ambiguously.
- **A future month can be launched.** The run then refuses it, with the reason in words; the plan does not warn first.
- **The end-of-service paper is only reached in two places:** the Congés row menu, as before, and the question asked after a contract termination when loans are still owed. It is not in the employee profile.
