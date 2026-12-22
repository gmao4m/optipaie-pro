-- ============================================================================
--  OptiPaie PRO - Migration 0055 : the change log of the online feature (1.68.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: NEW tables only, all empty. No existing row is updated,
--  emptied or deleted. A program that never turns the online option on never
--  writes one line in them.
--
--  These tables belong to the PC they are on: they never travel inside the copy
--  an online user receives (see ReplicaChanges.LocalTables).
--
--  SyncChanges    every row change of a save, kept until the other side says it
--                 has it (state pending -> sent -> acked, or refused / decision).
--                 One save = several rows with the same SaveId; it travels and is
--                 applied as one piece. ChangedFields / BaseValues = JSON:
--                 field -> new value / field -> the value the author saw before.
--  SyncApplied    every save applied here, by its id: the same save never twice.
--  SyncIdMap      a record created on an online user's PC gets its final number
--                 at the office: temporary number -> final number.
--  SyncStamps     who last wrote each field here, and the order number the
--                 server gave that change (the later one wins, never the clock).
--  SyncDecisions  what waits for the administrator: money touched on both sides,
--                 a delete against an edit. Nothing is overwritten meanwhile.
--  SyncHistory    a value replaced by a later one, kept and visible.
--  SyncBin        what a person deleted through the online feature, kept 30 days.
--  SyncState      small counters of this PC (its next save number, how far it read).
--  SyncLeases     who may calculate and close a month while offline.
-- ============================================================================

CREATE TABLE IF NOT EXISTS SyncChanges (
    ChangeId       TEXT    PRIMARY KEY,
    SaveId         TEXT    NOT NULL,
    DeviceId       TEXT    NOT NULL,
    DeviceSeq      INTEGER NOT NULL,
    OpIndex        INTEGER NOT NULL,
    EntityType     TEXT    NOT NULL,
    EntityId       TEXT    NOT NULL,
    Operation      TEXT    NOT NULL CHECK (Operation IN ('insert', 'update', 'delete')),
    ChangedFields  TEXT    NOT NULL,
    BaseValues     TEXT    NOT NULL,
    AuthorUser     TEXT    NULL,
    Section        TEXT    NULL,
    SchemaVersion  INTEGER NOT NULL,
    CreatedUtc     TEXT    NOT NULL,
    ClockOffset    INTEGER NOT NULL DEFAULT 0,
    State          TEXT    NOT NULL DEFAULT 'pending'
                   CHECK (State IN ('pending', 'sent', 'acked', 'refused', 'decision')),
    Attempts       INTEGER NOT NULL DEFAULT 0,
    LastError      TEXT    NULL,
    ServerSeq      INTEGER NULL,
    OriginSaveId   TEXT    NULL,
    IdMap          TEXT    NULL
);
CREATE INDEX IF NOT EXISTS IX_SyncChanges_Save  ON SyncChanges (SaveId, OpIndex);
CREATE INDEX IF NOT EXISTS IX_SyncChanges_State ON SyncChanges (State, DeviceSeq);
CREATE INDEX IF NOT EXISTS IX_SyncChanges_Row   ON SyncChanges (EntityType, EntityId);

CREATE TABLE IF NOT EXISTS SyncApplied (
    SaveId      TEXT    PRIMARY KEY,
    AppliedUtc  TEXT    NOT NULL,
    DeviceId    TEXT    NOT NULL,
    ServerSeq   INTEGER NULL,
    Result      TEXT    NOT NULL
);

CREATE TABLE IF NOT EXISTS SyncIdMap (
    DeviceId   TEXT    NOT NULL,
    TableName  TEXT    NOT NULL,
    TempId     INTEGER NOT NULL,
    FinalId    INTEGER NOT NULL,
    PRIMARY KEY (DeviceId, TableName, TempId)
);

CREATE TABLE IF NOT EXISTS SyncStamps (
    TableName  TEXT    NOT NULL,
    RowKey     TEXT    NOT NULL,
    Field      TEXT    NOT NULL,
    ServerSeq  INTEGER NULL,
    SaveId     TEXT    NOT NULL,
    AuthorUser TEXT    NULL,
    AtUtc      TEXT    NOT NULL,
    PRIMARY KEY (TableName, RowKey, Field)
);

CREATE TABLE IF NOT EXISTS SyncDecisions (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    SaveId        TEXT    NOT NULL,
    DeviceId      TEXT    NOT NULL,
    Kind          TEXT    NOT NULL CHECK (Kind IN ('money', 'delete-edit', 'edit-delete', 'same-key')),
    EntityType    TEXT    NOT NULL,
    EntityId      TEXT    NOT NULL,
    Field         TEXT    NULL,
    TheirValue    TEXT    NULL,
    TheirAuthor   TEXT    NULL,
    TheirUtc      TEXT    NULL,
    OurValue      TEXT    NULL,
    OurAuthor     TEXT    NULL,
    OurUtc        TEXT    NULL,
    State         TEXT    NOT NULL DEFAULT 'waiting' CHECK (State IN ('waiting', 'took-theirs', 'kept-ours')),
    DecidedBy     TEXT    NULL,
    DecidedUtc    TEXT    NULL,
    CreatedUtc    TEXT    NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_SyncDecisions_State ON SyncDecisions (State, SaveId);

CREATE TABLE IF NOT EXISTS SyncHistory (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    EntityType  TEXT    NOT NULL,
    EntityId    TEXT    NOT NULL,
    Field       TEXT    NOT NULL,
    OldValue    TEXT    NULL,
    OldAuthor   TEXT    NULL,
    NewValue    TEXT    NULL,
    NewAuthor   TEXT    NULL,
    SaveId      TEXT    NOT NULL,
    AtUtc       TEXT    NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_SyncHistory_Row ON SyncHistory (EntityType, EntityId);

CREATE TABLE IF NOT EXISTS SyncBin (
    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
    EntityType   TEXT    NOT NULL,
    EntityId     TEXT    NOT NULL,
    Content      TEXT    NOT NULL,
    DeletedBy    TEXT    NULL,
    DeletedUtc   TEXT    NOT NULL,
    SaveId       TEXT    NOT NULL,
    RestoredUtc  TEXT    NULL
);

CREATE TABLE IF NOT EXISTS SyncState (
    StateKey    TEXT PRIMARY KEY,
    StateValue  TEXT NULL
);

CREATE TABLE IF NOT EXISTS SyncLeases (
    CompanyId   INTEGER NOT NULL,
    PeriodYear  INTEGER NOT NULL,
    PeriodMonth INTEGER NOT NULL,
    Holder      TEXT    NOT NULL,
    HolderName  TEXT    NULL,
    UntilUtc    TEXT    NOT NULL,
    PRIMARY KEY (CompanyId, PeriodYear, PeriodMonth)
);

-- On the office's PC: every save received from an online user, kept until it is applied (or refused, with its reason).
-- A save that waits (for the administrator's choice, for a record of his that has not arrived, for a program update)
-- stays here; the server can then forget it. Nothing received is ever dropped.
CREATE TABLE IF NOT EXISTS SyncInbox (
    SaveId         TEXT    PRIMARY KEY,
    DeviceId       TEXT    NOT NULL,
    ServerSeq      INTEGER NOT NULL,
    Body           TEXT    NOT NULL,
    State          TEXT    NOT NULL DEFAULT 'waiting' CHECK (State IN ('waiting', 'decision', 'done')),
    Reason         TEXT,
    Result         TEXT,          -- the answer for his PC (JSON), once known
    ResultSent     INTEGER NOT NULL DEFAULT 0,
    ReceivedUtc    TEXT    NOT NULL,
    DoneUtc        TEXT
);
CREATE INDEX IF NOT EXISTS IX_SyncInbox_State ON SyncInbox (State, DeviceId, ServerSeq);

-- On the office's PC: what leaves for the online users (the answers to their saves, the office's changes), in order.
-- Written in the same transaction as what it reports; a line goes only when the server has it.
CREATE TABLE IF NOT EXISTS SyncOutbox (
    Id             INTEGER PRIMARY KEY AUTOINCREMENT,
    EntryId        TEXT    NOT NULL,
    ToKey          TEXT    NOT NULL,
    Body           TEXT    NOT NULL,
    CreatedUtc     TEXT    NOT NULL,
    UNIQUE (EntryId, ToKey)
);

-- On the office's PC: every row a person (or a save he made) deleted, by its key. The office's changes reach the online
-- users as « from copy A to copy B »; a row missing from B is passed on as a delete ONLY when it is in this list. A row
-- that is missing for any other reason (an older backup put back…) is never deleted anywhere.
CREATE TABLE IF NOT EXISTS SyncDeletes (
    Id             INTEGER PRIMARY KEY AUTOINCREMENT,
    TableName      TEXT    NOT NULL,
    RowKey         TEXT    NOT NULL,
    AtUtc          TEXT    NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_SyncDeletes_Row ON SyncDeletes (TableName, RowKey);
