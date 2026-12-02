-- ============================================================================
--  OptiPaie PRO - Migration 0048 : the loan and advance ledger
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: one NEW table. No existing table is altered, no existing row
--  is updated, emptied or deleted, and no saved payslip is touched. The
--  bootstrapper takes a pre-migration backup first.
--
--  LoanMovements — every movement of every loan and advance, append-only:
--    Kind 1 Granted          the amount granted
--         2 Deducted         an instalment withheld on a payslip (PayslipId)
--         3 Postponed        part of an instalment not withheld because the net would
--                            have gone negative; still owed (information, no effect)
--         4 Reversed         a payslip deduction undone with its payslip
--         5 Adjusted         the amount granted changed (signed: new - old)
--         6 Cancelled        the rest written off when the loan was cancelled
--         7 Settled          the loan reached zero (information, no effect)
--         8 ManualRepayment  repaid by hand, outside the payslip
--         9 ManualRemoved    a hand repayment removed
--        10 ExitSettlement   withheld from a leaver's end-of-service amount
--  The balance of a loan is COMPUTED from these rows; it is never stored.
--
--  HISTORY TAKEN OVER — no re-entry asked of the user:
--    * every live loan gets its « Granted » row (the amount granted today);
--    * every live repayment gets its « Deducted » (payroll) or « ManualRepayment »
--      (by hand) row, with its period and its payslip link.
--  These taken-over rows carry no instalment number and no balance-after: payslips
--  issued before 0048 therefore print exactly as before (no loan box).
--  So for every existing loan: computed balance = Principal - live repayments,
--  i.e. exactly the balance the program showed before this migration.
-- ============================================================================

CREATE TABLE IF NOT EXISTS LoanMovements (
    Id                INTEGER PRIMARY KEY AUTOINCREMENT,
    LoanId            INTEGER NOT NULL REFERENCES Loans(Id),
    EmployeeId        INTEGER NOT NULL REFERENCES Employees(Id),
    Kind              INTEGER NOT NULL CHECK (Kind BETWEEN 1 AND 10),
    Year              INTEGER NULL,
    Month             INTEGER NULL CHECK (Month IS NULL OR Month BETWEEN 1 AND 12),
    Amount            TEXT    NOT NULL DEFAULT '0',
    PayslipId         INTEGER NULL,
    InstallmentNo     INTEGER NULL,
    InstallmentCount  INTEGER NULL,
    BalanceAfter      TEXT    NULL,
    Note              TEXT    NULL,
    CreatedAtUtc      TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS IX_LoanMovements_Loan     ON LoanMovements (LoanId, Id);
CREATE INDEX IF NOT EXISTS IX_LoanMovements_Payslip  ON LoanMovements (PayslipId);
CREATE INDEX IF NOT EXISTS IX_LoanMovements_Employee ON LoanMovements (EmployeeId);

INSERT INTO LoanMovements (LoanId, EmployeeId, Kind, Year, Month, Amount, PayslipId, Note, CreatedAtUtc)
SELECT l.Id, l.EmployeeId, 1, l.StartYear, l.StartMonth, l.Principal, NULL,
       'Reprise de l''historique (0048)', l.CreatedAtUtc
FROM Loans l
WHERE l.IsDeleted = 0
  AND NOT EXISTS (SELECT 1 FROM LoanMovements m WHERE m.LoanId = l.Id);

INSERT INTO LoanMovements (LoanId, EmployeeId, Kind, Year, Month, Amount, PayslipId, Note, CreatedAtUtc)
SELECT r.LoanId, l.EmployeeId, CASE WHEN r.IsManual = 1 THEN 8 ELSE 2 END, r.Year, r.Month, r.Amount, r.PayslipId,
       'Reprise de l''historique (0048)', r.CreatedAtUtc
FROM LoanRepayments r
INNER JOIN Loans l ON l.Id = r.LoanId
WHERE r.IsDeleted = 0
  AND l.IsDeleted = 0
  AND NOT EXISTS (SELECT 1 FROM LoanMovements m WHERE m.LoanId = r.LoanId AND m.Kind IN (2, 8));
