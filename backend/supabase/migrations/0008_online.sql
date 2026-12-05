-- ============================================================================
--  OptiPaie PRO 1.54.0 — the online feature (optional, paid).
--  Additive. Deploy the functions FIRST (the new resolveModules leaves « online » out of the
--  signed token), then run this file.
--  Everything stored here is encrypted on the customer's PC. The server has no key.
-- ============================================================================

insert into modules (product_id, key, name_fr, name_ar, sort_order, is_core)
select id, 'online', 'Utilisateurs en ligne', 'المستخدمون أونلاين', 110, false
from products where key = 'payroll'
on conflict (product_id, key) do nothing;

-- One per licence, deleted (with everything below) when the customer turns the option off.
create table if not exists online_workspaces (
  id         uuid primary key default gen_random_uuid(),
  license_id uuid not null unique references licenses (id) on delete cascade,
  host_hash  text not null,
  created_at timestamptz not null default now()
);

create table if not exists online_members (
  id             uuid primary key default gen_random_uuid(),
  workspace_id   uuid not null references online_workspaces (id) on delete cascade,
  token_hash     text not null unique,
  status         text not null default 'new' check (status in ('new', 'waiting', 'active')),
  device_hash    text,
  snapshot_rev   bigint not null default 0,
  snapshot_parts int not null default 0,
  last_seen_at   timestamptz,
  created_at     timestamptz not null default now()
);
create index if not exists ix_online_members_ws on online_members (workspace_id);

-- What waits for the administrator's PC. « kept » = entered while his program was closed (one list per user).
create table if not exists online_messages (
  id           bigint generated always as identity primary key,
  workspace_id uuid not null references online_workspaces (id) on delete cascade,
  member_id    uuid not null references online_members (id) on delete cascade,
  kept         boolean not null default false,
  body         text not null,
  created_at   timestamptz not null default now()
);
create index if not exists ix_online_messages_ws on online_messages (workspace_id, id);
create index if not exists ix_online_messages_member on online_messages (member_id, id);

-- The encrypted copy of the data, cut in parts.
create table if not exists online_blobs (
  id        bigint generated always as identity primary key,
  member_id uuid not null references online_members (id) on delete cascade,
  rev       bigint not null,
  part      int not null,
  data      text not null,
  unique (member_id, rev, part)
);

-- No policy at all: only the function (service role) reads or writes these tables.
alter table online_workspaces enable row level security;
alter table online_members    enable row level security;
alter table online_messages   enable row level security;
alter table online_blobs      enable row level security;
