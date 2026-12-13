-- ============================================================================
--  OptiPaie PRO - Migration 0053 : the employee « sans contrat » (1.63.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: one NEW table and one NEW column. No existing row is
--  updated, emptied or deleted. The bootstrapper takes a pre-migration backup
--  first.
--
--  EmployeeContractKinds  « Avec contrat / Sans contrat », from a month, forward
--                         only. An employee with NO row is « avec contrat » -
--                         so every employee that exists today stays « avec
--                         contrat » and nothing about his pay changes. The
--                         kind of a month is the row with the latest FromDate
--                         on or before the first day of that month.
--  Payslips.WithoutContract  frozen on the payslip when it is calculated (0 for
--                         every payslip that exists today): a saved payslip is
--                         reprinted, declared and counted as it was paid, never
--                         from the employee's current kind.
-- ============================================================================

CREATE TABLE IF NOT EXISTS EmployeeContractKinds (
    Id               INTEGER PRIMARY KEY AUTOINCREMENT,
    EmployeeId       INTEGER NOT NULL REFERENCES Employees(Id),
    FromDate         TEXT    NOT NULL,
    WithoutContract  INTEGER NOT NULL CHECK (WithoutContract IN (0, 1)),
    CreatedAtUtc     TEXT    NOT NULL,
    CreatedBy        TEXT    NULL
);
CREATE INDEX IF NOT EXISTS IX_EmployeeContractKinds_Employee ON EmployeeContractKinds (EmployeeId, FromDate);

ALTER TABLE Payslips ADD COLUMN WithoutContract INTEGER NOT NULL DEFAULT 0 CHECK (WithoutContract IN (0, 1));
