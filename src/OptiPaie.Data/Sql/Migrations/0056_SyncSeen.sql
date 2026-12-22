-- ============================================================================
--  OptiPaie PRO - Migration 0056 : the compact list of saves already taken (1.68.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: one NEW table, empty. No existing row is updated, emptied or
--  deleted by this script.
--
--  SyncSeen   A save finished more than 180 days ago leaves SyncApplied / SyncInbox
--             (about 480 bytes a save) and keeps only its number and its outcome
--             here (WITHOUT ROWID: the number is stored once). A replay of it, even
--             years later, is still recognised and does nothing (exactly once).
--             Belongs to the PC it is on: it never travels.
-- ============================================================================

CREATE TABLE IF NOT EXISTS SyncSeen (
    SaveId  TEXT NOT NULL PRIMARY KEY,
    Result  TEXT NOT NULL
) WITHOUT ROWID;
