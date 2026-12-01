-- ============================================================================
--  OptiPaie PRO - Migration 0047 : leave balances that are calculated, leave on the payslip
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: two NEW tables. No existing table is altered, no existing row
--  is updated, emptied or deleted, and no saved payslip is touched. The
--  bootstrapper takes a pre-migration backup first.
--
--  1. LeaveOpeningBalances — one row per employee (at most one live row):
--       AsOfDate / Days   the employee's remaining annual leave on that date, typed
--                         once when a company starts using the program. NULL = no
--                         opening balance (the balance is computed from the hire date).
--       SouthExtraDays    extra annual days of the southern wilayas for THIS employee
--                         (art. 42). NULL = the company's value (0 unless set).
--     An empty table = every balance computed exactly as before.
--
--  2. PayslipLeaveDays — what the month's leave did to ONE payslip, frozen when the
--     payslip is saved, so a reprint always shows the same lines:
--       Kind = 1  leave days of the month (label, who pays, days, amount withheld)
--       Kind = 2  recovery days earned instead of paying rest-day / holiday hours
--     Payslips saved before 0047 have no row here and print exactly as before.
--     These rows are display data: they never enter any payslip figure.
-- ============================================================================

CREATE TABLE IF NOT EXISTS LeaveOpeningBalances (
    Id              INTEGER PRIMARY KEY AUTOINCREMENT,
    EmployeeId      INTEGER NOT NULL REFERENCES Employees(Id),
    AsOfDate        TEXT    NULL,
    Days            TEXT    NULL,
    SouthExtraDays  TEXT    NULL,
    CreatedAtUtc    TEXT    NOT NULL,
    UpdatedAtUtc    TEXT    NULL,
    IsDeleted       INTEGER NOT NULL DEFAULT 0 CHECK (IsDeleted IN (0, 1))
);

CREATE INDEX IF NOT EXISTS IX_LeaveOpeningBalances_Employee ON LeaveOpeningBalances(EmployeeId, IsDeleted);

CREATE TABLE IF NOT EXISTS PayslipLeaveDays (
    Id              INTEGER PRIMARY KEY AUTOINCREMENT,
    PayslipId       INTEGER NOT NULL REFERENCES Payslips(Id),
    Kind            INTEGER NOT NULL CHECK (Kind IN (1, 2)),
    LeaveTypeId     INTEGER NULL,
    LabelFr         TEXT    NOT NULL,
    LabelAr         TEXT    NULL,
    Category        INTEGER NULL,
    Days            TEXT    NOT NULL,
    WithheldAmount  TEXT    NULL,
    CreatedAtUtc    TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS IX_PayslipLeaveDays_Payslip ON PayslipLeaveDays(PayslipId);
