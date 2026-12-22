-- ============================================================================
--  Rollback of 0018_online_changes (1.68.0). Run in the SQL editor ONLY if 1.68.0's server part must be taken back.
--  Removes exactly what 0018 added — nothing else. 1.66.0 / 1.67.0 programs never use these objects.
--  What it loses: saves still WAITING on the server between a 1.68.0 online user and his office (they stay on both
--  PCs' own change logs and are sent again when the server part comes back: nothing typed is lost).
-- ============================================================================
begin;
drop function if exists online_put(uuid, text, text, text, int, text);
drop table if exists online_leases;
drop table if exists online_changes;
commit;
