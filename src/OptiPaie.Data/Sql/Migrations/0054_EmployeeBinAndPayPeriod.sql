-- ============================================================================
--  OptiPaie PRO - Migration 0054 : the 30-day bin and the pay period (1.67.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: two NEW tables (empty) and two NEW columns (empty). No
--  existing row is updated, emptied or deleted. The bootstrapper takes a
--  pre-migration backup first.
--
--  EmployeeBin      one line per employee erased with « Supprimer definitivement ».
--                   Content = every row he had, as it was, so that « Restaurer »
--                   puts all of it back. Kept 30 days, then removed for good.
--                   Belongs to this PC: it never travels to an online user.
--  PayPeriodRules   « Periode de paie » of a company, from a month, forward only.
--                   A company with NO row pays by calendar month - so every company
--                   that exists today keeps the calendar month.
--                   StartDay 1 = calendar month. InStartMonth 0 = the payslip belongs to
--                   the month the period ENDS in, 1 = to the month it STARTS in.
--  Payslips.CoversFrom / CoversTo   the days the payslip pays, frozen when it is
--                   saved. NULL = the whole calendar month (every payslip of today).
-- ============================================================================

CREATE TABLE IF NOT EXISTS EmployeeBin (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    CompanyId     INTEGER NOT NULL,
    EmployeeId    INTEGER NOT NULL,
    Name          TEXT    NOT NULL,
    Counts        TEXT    NOT NULL,
    Content       BLOB    NOT NULL,
    DeletedBy     TEXT    NULL,
    DeletedAtUtc  TEXT    NOT NULL
);

CREATE TABLE IF NOT EXISTS PayPeriodRules (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    CompanyId     INTEGER NOT NULL REFERENCES Companies(Id),
    FromYear      INTEGER NOT NULL,
    FromMonth     INTEGER NOT NULL CHECK (FromMonth BETWEEN 1 AND 12),
    StartDay      INTEGER NOT NULL CHECK (StartDay BETWEEN 1 AND 28),
    InStartMonth  INTEGER NOT NULL DEFAULT 0 CHECK (InStartMonth IN (0, 1)),
    CreatedAtUtc  TEXT    NOT NULL,
    CreatedBy     TEXT    NULL,
    UNIQUE (CompanyId, FromYear, FromMonth)
);

ALTER TABLE Payslips ADD COLUMN CoversFrom TEXT NULL;
ALTER TABLE Payslips ADD COLUMN CoversTo   TEXT NULL;
