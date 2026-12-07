-- ============================================================================
--  OptiPaie PRO - Migration 0052 : fingerprint clocks (1.57.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: four NEW tables. No existing table is altered, no existing
--  row is updated, emptied or deleted. A customer who never links a clock keeps
--  these four tables empty for ever. The bootstrapper takes a pre-migration
--  backup first.
--
--  TimeClockDevices  the clocks linked once, for ever (address, model, serial).
--  TimeClockLinks    device user (door + user number) -> employee, or « ignored
--                    for ever ». The user number is the permanent link.
--  TimeClockPunches  OUR OWN record of every punch already imported, by door,
--                    user number and exact second. The device log is never
--                    cleared; this record makes a second import change nothing
--                    and keeps the days readable after someone clears the device.
--  TimeClockDays     what the import last wrote into an attendance day (a short
--                    fingerprint). A day that no longer matches it was typed by a
--                    human, and is never overwritten without the user's choice.
-- ============================================================================

CREATE TABLE IF NOT EXISTS TimeClockDevices (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    CompanyId     INTEGER NOT NULL REFERENCES Companies(Id),
    Name          TEXT    NULL,
    Address       TEXT    NULL,
    Port          INTEGER NOT NULL DEFAULT 4370,
    Udp           INTEGER NOT NULL DEFAULT 0,
    CommKey       INTEGER NOT NULL DEFAULT 0,
    SerialNumber  TEXT    NULL,
    Model         TEXT    NULL,
    SourceKey     TEXT    NOT NULL,
    LastReadUtc   TEXT    NULL,
    IsDeleted     INTEGER NOT NULL DEFAULT 0,
    CreatedAtUtc  TEXT    NOT NULL,
    UpdatedAtUtc  TEXT    NULL
);
CREATE INDEX IF NOT EXISTS IX_TimeClockDevices_Company ON TimeClockDevices (CompanyId, IsDeleted);

CREATE TABLE IF NOT EXISTS TimeClockLinks (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    CompanyId     INTEGER NOT NULL REFERENCES Companies(Id),
    SourceKey     TEXT    NOT NULL,
    UserNumber    TEXT    NOT NULL,
    DeviceName    TEXT    NULL,
    Card          TEXT    NULL,
    EmployeeId    INTEGER NULL REFERENCES Employees(Id),
    Ignored       INTEGER NOT NULL DEFAULT 0,
    ByUser        INTEGER NOT NULL DEFAULT 0,
    Level         INTEGER NOT NULL DEFAULT 0,
    Reason        TEXT    NULL,
    CreatedAtUtc  TEXT    NOT NULL,
    UpdatedAtUtc  TEXT    NULL,
    UNIQUE (CompanyId, SourceKey, UserNumber)
);
CREATE INDEX IF NOT EXISTS IX_TimeClockLinks_Employee ON TimeClockLinks (EmployeeId);

CREATE TABLE IF NOT EXISTS TimeClockPunches (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    CompanyId     INTEGER NOT NULL REFERENCES Companies(Id),
    SourceKey     TEXT    NOT NULL,
    UserNumber    TEXT    NOT NULL,
    PunchTime     TEXT    NOT NULL,
    State         INTEGER NOT NULL DEFAULT 0,
    ImportedAtUtc TEXT    NOT NULL,
    UNIQUE (CompanyId, SourceKey, UserNumber, PunchTime)
);
CREATE INDEX IF NOT EXISTS IX_TimeClockPunches_Time ON TimeClockPunches (CompanyId, PunchTime);

CREATE TABLE IF NOT EXISTS TimeClockDays (
    EmployeeId    INTEGER NOT NULL REFERENCES Employees(Id),
    WorkDate      TEXT    NOT NULL,
    Fingerprint   TEXT    NOT NULL,
    WrittenAtUtc  TEXT    NOT NULL,
    PRIMARY KEY (EmployeeId, WorkDate)
);
