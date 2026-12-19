-- ============================================================================
--  OptiPaie PRO 1.66.0 — an online key made ON DEMAND: places + months, for nobody in particular.
--  The admin presses one button; the key belongs to nobody until a customer types it, then to that licence for ever.
--  ADDITIVE. Deploy order: this file FIRST, then « online », then activate-module. Until then such a key is simply
--  « unknown » to the old function; nothing else changes.
--    · no licence, no subscription and no existing key is changed by this file;
--    · the keys made for one licence (generate_online_key, 1.55.0) keep their own rule, byte for byte;
--    · the desktop program never reads these tables, and its signed licence never contains « online »: nothing here can
--      stop a customer's offline program.
--  Run in the SQL Editor of the licence project. Every admin function refuses anyone who is not in admin_users.
-- ============================================================================

-- A key may now belong to no licence. on_demand stays true after use: it says which rule the key follows.
alter table activation_keys alter column license_id drop not null;
alter table activation_keys add column if not exists on_demand boolean not null default false;
-- The end of the places THIS key paid for (written when it is typed). Every key keeps its own; none ever moves another's.
alter table activation_keys add column if not exists seats_until timestamptz;
do $$ begin
  if not exists (select 1 from pg_constraint where conname = 'activation_keys_owner_check') then
    -- only an on-demand key may be without a licence, and never once it is used
    alter table activation_keys add constraint activation_keys_owner_check
      check (license_id is not null or (on_demand and status <> 'used'));
  end if;
end $$;

-- ---- the key itself: ONLINE-XXXXX-XXXXX-XXXXX (a licence key is PAY-XXXX-XXXX-XXXX). --------------------------------
-- 75 random bits from the server's cryptographic generator: whoever holds the key can use it, so it cannot be guessed.
create or replace function gen_online_key()
returns text
language plpgsql
volatile
set search_path = public
as $$
declare
  charset constant text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';   -- 32 signs, none that looks like another
  raw bytea := sha256(uuid_send(gen_random_uuid()) || uuid_send(gen_random_uuid()));
  result text := 'ONLINE';
begin
  for i in 0..14 loop
    if i % 5 = 0 then result := result || '-'; end if;
    result := result || substr(charset, get_byte(raw, i) % 32 + 1, 1);
  end loop;
  return result;
end;
$$;
revoke all on function gen_online_key() from public, anon, authenticated;

-- ---- 1. The button: places + months → one key --------------------------------------------------------------------
create or replace function admin_new_online_key(p_seats int, p_months int)
returns table (id uuid, key_code text)
language plpgsql
security definer
set search_path = public
as $$
declare
  v_code text;
  v_id   uuid;
  v_who  text := coalesce((select u.email from auth.users u where u.id = auth.uid()), 'admin');
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  if p_seats is null or p_seats < 1 or p_seats > 1000 then raise exception 'Sièges : de 1 à 1000.'; end if;
  if p_months is null or p_months < 1 or p_months > 60 then raise exception 'Durée : de 1 à 60 mois.'; end if;
  loop
    v_code := gen_online_key();
    exit when not exists (select 1 from activation_keys a where a.key_code = v_code);
  end loop;
  insert into activation_keys (license_id, module_key, key_code, seats, months, on_demand)
  values (null, 'online', v_code, p_seats, p_months, true)
  returning activation_keys.id into v_id;
  insert into audit_log (admin_email, action, details)
  values (v_who, 'online_key.generate', jsonb_build_object('module', 'online', 'key_code', v_code, 'seats', p_seats, 'months', p_months));
  return query select v_id, v_code;
end;
$$;
revoke all on function admin_new_online_key(int, int) from public, anon;
grant execute on function admin_new_online_key(int, int) to authenticated;

-- ---- 2. The record: every online key, newest first. « expires_at » = the end of the places this key paid for. ------
create or replace function admin_online_keys()
returns table (
  id uuid, key_code text, seats int, months int, created_at timestamptz, status text, on_demand boolean,
  company_name text, license_key text, used_at timestamptz, expires_at timestamptz
)
language plpgsql
stable
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query
  select k.id, k.key_code, k.seats, k.months, k.created_at, k.status, k.on_demand,
         l.company_name, l.license_key, k.used_at,
         case when k.status = 'used' then case when k.on_demand then k.seats_until else m.expires_at end end
  from activation_keys k
  left join licenses l on l.id = k.license_id
  left join license_modules m on m.license_id = k.license_id and m.module_key = 'online'
  where k.module_key = 'online'
  order by k.created_at desc, k.id desc
  limit 1000;
end;
$$;
revoke all on function admin_online_keys() from public, anon;
grant execute on function admin_online_keys() to authenticated;

-- ---- 3. Cancel a key nobody has used. A used one is refused: what a customer has is never taken back here. ---------
create or replace function admin_cancel_online_key(p_id uuid)
returns void
language plpgsql
security definer
set search_path = public
as $$
declare
  v_key activation_keys%rowtype;
  v_who text := coalesce((select u.email from auth.users u where u.id = auth.uid()), 'admin');
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  update activation_keys a set status = 'revoked'
  where a.id = p_id and a.module_key = 'online' and a.status = 'unused'
  returning * into v_key;
  if v_key.id is null then raise exception 'Cette clé ne peut plus être annulée : elle est déjà utilisée ou annulée.'; end if;
  insert into audit_log (admin_email, action, license_id, details)
  values (v_who, 'online_key.cancel', v_key.license_id,
          jsonb_build_object('module', 'online', 'key_code', v_key.key_code, 'seats', v_key.seats, 'months', v_key.months));
end;
$$;
revoke all on function admin_cancel_online_key(uuid) from public, anon;
grant execute on function admin_cancel_online_key(uuid) to authenticated;

-- ---- 4. What a licence has now: every key is a batch of places until ITS date; what was sold the old way (the
-- « online » row of license_modules) is one more batch, untouched. Same rule as planNow in _shared/plan.ts: places are closed
-- at 04:00 after their last day. seats = paid for now · until = the first end to come · ending = how many end that day.
create or replace function online_plan(p_license_id uuid)
returns table (seats int, until timestamptz, ending int, running boolean)
language sql
stable
set search_path = public
as $$
  with b as (
    select k.seats as n, k.seats_until as u from activation_keys k
    where k.license_id = p_license_id and k.module_key = 'online' and k.on_demand and k.status = 'used' and k.seats_until is not null
    union all
    select m.seats, m.expires_at from license_modules m where m.license_id = p_license_id and m.module_key = 'online' and m.seats >= 1
  ), live as (select n, coalesce(u, 'infinity') as u from b where u is null or u + interval '4 hours' >= now()),
  f as (select min(u) as u from live), g as (select max(u) as u from b)
  select case when exists (select 1 from live) then (select sum(n) from live) else coalesce((select sum(n) from b where u = (select u from g)), 0) end::int,
         case when exists (select 1 from live) then nullif((select u from f), 'infinity') else (select u from g) end,
         case when exists (select 1 from live) then case when (select u from f) = 'infinity' then 0 else (select sum(n) from live where u = (select u from f)) end
              else coalesce((select sum(n) from b where u = (select u from g)), 0) end::int,
         exists (select 1 from live);
$$;
revoke all on function online_plan(uuid) from public, anon, authenticated;

-- ---- 5. A customer types it. One transaction: either the key is used AND he has his places, or nothing happened. -----
-- The key's places run from today for the key's months: their own date, whatever he already has. Nothing else is written:
-- the places sold the old way and the other keys keep their numbers and their dates.
-- Days are Algiers days; the last day is whole (23:59:59). 31 January + 1 month = 28/29 February.
create or replace function redeem_online_key(p_key_code text, p_license_id uuid, p_device text)
returns table (result text, seats int, until timestamptz, ending int, key_seats int, key_months int)
language plpgsql
security definer
set search_path = public
as $$
declare
  v_key   activation_keys%rowtype;
  v_lic   licenses%rowtype;
  v_until timestamptz;
begin
  select * into v_key from activation_keys a where a.key_code = p_key_code for update;  -- two PCs at once: the second waits, then reads « used »
  if v_key.id is null or not v_key.on_demand or v_key.module_key <> 'online' or v_key.seats is null or v_key.months is null then
    return query select 'key_invalid', null::int, null::timestamptz, null::int, null::int, null::int; return;
  end if;
  if v_key.status = 'used'    then return query select 'key_used',    null::int, null::timestamptz, null::int, null::int, null::int; return; end if;
  if v_key.status <> 'unused' then return query select 'key_revoked', null::int, null::timestamptz, null::int, null::int, null::int; return; end if;

  select * into v_lic from licenses l where l.id = p_license_id for update;
  if v_lic.id is null or v_lic.status <> 'active' then
    return query select 'license_inactive', null::int, null::timestamptz, null::int, null::int, null::int; return;
  end if;

  -- Suspended by the owner (not paid): a small key must not bring every unpaid place back. Refused, the key stays good.
  if exists (select 1 from license_modules m where m.license_id = v_lic.id and m.module_key = 'online' and not m.enabled
             and (m.seats >= 1 or exists (select 1 from activation_keys a where a.license_id = v_lic.id and a.module_key = 'online' and a.status = 'used'))) then
    return query select 'online_suspended', null::int, null::timestamptz, null::int, null::int, null::int; return;
  end if;

  v_until := (((now() at time zone 'Africa/Algiers')::date + make_interval(months => v_key.months))::date + time '23:59:59')
             at time zone 'Africa/Algiers';
  update activation_keys a set status = 'used', used_at = now(), used_device = p_device, license_id = v_lic.id, seats_until = v_until
  where a.id = v_key.id;
  -- The online layer is on for this licence. An existing row keeps its own places and date.
  insert into license_modules as m (license_id, product_id, module_key, enabled, activated_at)
  values (v_lic.id, v_lic.product_id, 'online', true, now())
  on conflict (license_id, module_key) do update set enabled = true;
  return query select 'ok', p.seats, p.until, p.ending, v_key.seats, v_key.months from online_plan(v_lic.id) p;
end;
$$;
revoke all on function redeem_online_key(text, uuid, text) from public, anon, authenticated;
grant execute on function redeem_online_key(text, uuid, text) to service_role;

-- ---- 6. « Abonnements en ligne »: the same list, the same columns, now counting every key. « expires_at » = the first end to come.
create or replace function admin_online_subscriptions()
returns table (
  license_id     uuid,
  license_key    text,
  company_name   text,
  email          text,
  seats          int,
  expires_at     timestamptz,
  enabled        boolean,
  status         text,
  members        int,
  members_joined int,
  last_seen      timestamptz,
  storage_bytes  bigint,
  sold_keys      int,
  last_sale      timestamptz
)
language plpgsql
stable
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query
  select l.id, l.license_key, l.company_name, l.email,
         p.seats, p.until, m.enabled,
         case when not m.enabled then 'suspended'
              when not p.running then 'expired'
              when p.until is not null and p.until < now() + interval '30 days' then 'soon'
              else 'active' end,
         coalesce(x.members, 0), coalesce(x.joined, 0), x.last_seen,
         coalesce(x.bytes, 0),
         coalesce(k.n, 0), k.last
  from license_modules m
  join licenses l on l.id = m.license_id
  cross join lateral online_plan(l.id) p
  left join lateral (
    select count(om.id)::int as members,
           count(om.id) filter (where om.status = 'active')::int as joined,
           max(om.last_seen_at) as last_seen,
           (coalesce((select sum(length(b.data)) from online_blobs b join online_members bm on bm.id = b.member_id where bm.workspace_id = w.id), 0)
            + coalesce((select sum(length(g.body)) from online_messages g where g.workspace_id = w.id), 0))::bigint as bytes
    from online_workspaces w
    left join online_members om on om.workspace_id = w.id
    where w.license_id = l.id
    group by w.id
  ) x on true
  left join lateral (
    select count(*)::int as n, max(a.created_at) as last from activation_keys a
    where a.license_id = l.id and a.module_key = 'online'
  ) k on true
  where m.module_key = 'online'
    and (m.seats is not null or m.expires_at is not null or p.seats > 0
         or m.enabled and exists (select 1 from activation_keys a where a.license_id = l.id and a.module_key = 'online'))
  order by p.until nulls last, l.company_name;
end;
$$;
revoke all on function admin_online_subscriptions() from public, anon;
grant execute on function admin_online_subscriptions() to authenticated;

-- ---- 7. « Ajouter des places » belongs to what was sold the old way: it changes that row's number, until that row's date.
-- A customer who only has keys has no such row to raise (it would have no end date): he gets a key.
alter function admin_online_set_seats(text, int) rename to admin_online_set_seats_unguarded;
revoke all on function admin_online_set_seats_unguarded(text, int) from public, anon, authenticated;
create function admin_online_set_seats(p_license_key text, p_seats int)
returns table (seats int, expires_at timestamptz)
language plpgsql
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  if not exists (select 1 from license_modules m join licenses l on l.id = m.license_id
                 where l.license_key = upper(p_license_key) and m.module_key = 'online' and m.seats >= 1) then
    raise exception 'Ce client a ses places par des clés, chacune avec sa date : faites-lui une nouvelle clé en ligne.';
  end if;
  return query select u.seats, u.expires_at from admin_online_set_seats_unguarded(p_license_key, p_seats) u;
end;
$$;
revoke all on function admin_online_set_seats(text, int) from public, anon;
grant execute on function admin_online_set_seats(text, int) to authenticated;

-- ---- rollback (deploy the previous activate-module first) ------------------------------------------------------------
-- drop function admin_online_set_seats(text, int); alter function admin_online_set_seats_unguarded(text, int) rename to admin_online_set_seats;
-- (run section 2 of 0015 again: the former admin_online_subscriptions)
-- drop function redeem_online_key(text, uuid, text); drop function online_plan(uuid); drop function admin_cancel_online_key(uuid);
-- drop function admin_online_keys(); drop function admin_new_online_key(int, int); drop function gen_online_key();
-- delete from activation_keys where license_id is null;   -- unused on-demand keys only
-- alter table activation_keys drop constraint activation_keys_owner_check;
-- alter table activation_keys drop column on_demand, drop column seats_until; alter table activation_keys alter column license_id set not null;
