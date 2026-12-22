-- ============================================================================
--  OptiPaie PRO 1.68.0 — the online feature works offline in both directions.
--  ADDITIVE: two new tables and one function. No licence, key, subscription, member or message row is changed.
--  Deploy order: this file FIRST, then « online ». Until « online » is redeployed nothing uses these tables.
--
--  online_changes   every save of one PC for another one, sealed on the customer's PC (this server cannot read it).
--                   « id » is the ORDER NUMBER: given here, never by a PC's clock. A save is kept until the PC it is
--                   for says it has it; there is no limit of days or count.
--  online_leases    who may calculate and close a month while offline (« le mois »), so that two PCs never make
--                   two different payrolls of one month without seeing each other.
-- ============================================================================

create table if not exists online_changes (
  id            bigserial primary key,
  workspace_id  uuid   not null references online_workspaces(id) on delete cascade,
  to_key        text   not null,            -- 'office' or the member's id
  from_key      text   not null,            -- 'office' or the member's id
  change_id     text   not null,            -- given by the PC that made it: the same save is kept once, whatever happens
  schema        int    not null default 0,  -- the version of the data, readable: a mismatch is refused before anything moves
  body          text   not null,
  created_at    timestamptz not null default now(),
  unique (workspace_id, to_key, change_id)
);
create index if not exists ix_online_changes_to on online_changes (workspace_id, to_key, id);

create table if not exists online_leases (
  workspace_id  uuid   not null references online_workspaces(id) on delete cascade,
  period        text   not null,            -- '<company>:<year>-<month>'
  holder        text   not null,            -- 'office' or the member's id
  holder_name   text,
  until_at      timestamptz not null,
  primary key (workspace_id, period)
);

alter table online_changes enable row level security;
alter table online_leases  enable row level security;
-- No policy: only the « online » function (service role) reads or writes them.

-- One save in, one order number out. The workspace row is locked while the number is given and the row written,
-- so the numbers become visible in their order: a PC reading « after 41 » can never miss a 41 still being written.
create or replace function online_put(p_ws uuid, p_to text, p_from text, p_change text, p_schema int, p_body text)
returns bigint
language plpgsql
volatile
security definer
set search_path = public
as $$
declare
  found bigint;
begin
  perform 1 from online_workspaces where id = p_ws for update;
  select id into found from online_changes where workspace_id = p_ws and to_key = p_to and change_id = p_change;
  if found is not null then return found; end if;            -- the same save sent again: the number it already has
  insert into online_changes (workspace_id, to_key, from_key, change_id, schema, body)
  values (p_ws, p_to, p_from, p_change, p_schema, p_body)
  returning id into found;
  return found;
end $$;

revoke all on function online_put(uuid, text, text, text, int, text) from public, anon, authenticated;
