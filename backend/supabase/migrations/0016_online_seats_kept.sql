-- ============================================================================
--  OptiPaie PRO 1.61.2 — the number of online places (and the end date) can no longer be lost.
--  Before: they lived only on the licence's « online » row of license_modules. Deleting that row and adding it back
--  (by hand, in the table editor) brought it back with seats NULL: the admin console showed « 2 sur 0 ».
--  Now: a copy of both is kept in online_seats_kept, written each time the row gets them, and given back to the row
--  when it is ADDED AGAIN without them. Nothing else changes:
--    · a row that already exists is never touched by the restore (an update or an upsert onto it is as before);
--    · a value written on the row always wins; the copy only fills what is missing on a re-added row;
--    · deleting the whole licence still deletes everything (cascade);
--    · the desktop program never reads either table: nothing here can stop a customer's program.
--  ADDITIVE. Run in the SQL Editor of the licence project.
-- ============================================================================

create table if not exists online_seats_kept (
  license_id uuid primary key references licenses(id) on delete cascade,
  seats      int check (seats is null or seats between 1 and 1000),
  expires_at timestamptz,
  updated_at timestamptz not null default now()
);
alter table online_seats_kept enable row level security;   -- no policy: only the triggers (definer) write it
revoke all on online_seats_kept from anon, authenticated;

-- Each time the « online » row carries places or an end date, the copy follows it.
create or replace function online_seats_keep()
returns trigger
language plpgsql
security definer
set search_path = public
as $$
begin
  if new.module_key = 'online' and (new.seats is not null or new.expires_at is not null) then
    insert into online_seats_kept (license_id, seats, expires_at, updated_at)
    values (new.license_id, new.seats, new.expires_at, now())
    on conflict (license_id) do update
      set seats      = coalesce(excluded.seats, online_seats_kept.seats),
          expires_at = coalesce(excluded.expires_at, online_seats_kept.expires_at),
          updated_at = now();
  end if;
  return new;
end;
$$;
revoke all on function online_seats_keep() from public, anon, authenticated;

-- A re-added « online » row (none exists for that licence right now) gets back what it is missing.
create or replace function online_seats_restore()
returns trigger
language plpgsql
security definer
set search_path = public
as $$
declare
  v_seats int;
  v_until timestamptz;
begin
  if new.module_key = 'online'
     and (new.seats is null or new.expires_at is null)
     and not exists (select 1 from license_modules x where x.license_id = new.license_id and x.module_key = 'online') then
    select k.seats, k.expires_at into v_seats, v_until from online_seats_kept k where k.license_id = new.license_id;
    if found then
      new.seats      := coalesce(new.seats, v_seats);
      new.expires_at := coalesce(new.expires_at, v_until);
    end if;
  end if;
  return new;
end;
$$;
revoke all on function online_seats_restore() from public, anon, authenticated;

drop trigger if exists online_seats_restore on license_modules;
create trigger online_seats_restore before insert on license_modules
  for each row execute function online_seats_restore();

drop trigger if exists online_seats_keep on license_modules;
create trigger online_seats_keep after insert or update of seats, expires_at on license_modules
  for each row execute function online_seats_keep();

-- The places and end dates already sold (read from the rows as they are; no licence row is changed).
insert into online_seats_kept (license_id, seats, expires_at)
select m.license_id, m.seats, m.expires_at
from license_modules m
where m.module_key = 'online' and (m.seats is not null or m.expires_at is not null)
on conflict (license_id) do nothing;

-- Rows already wrong (sold — a key with places was used — but seats missing): listed, for the owner to see.
-- On 2026-12-11 this list was EMPTY on the live server (one online subscription, 1 place = its key's 1 place).
-- select l.license_key, m.seats, (select max(k.seats) from activation_keys k where k.license_id = m.license_id
--   and k.module_key = 'online' and k.status = 'used') as key_seats
-- from license_modules m join licenses l on l.id = m.license_id
-- where m.module_key = 'online' and m.seats is null
--   and exists (select 1 from activation_keys k where k.license_id = m.license_id and k.module_key = 'online' and k.status = 'used');
