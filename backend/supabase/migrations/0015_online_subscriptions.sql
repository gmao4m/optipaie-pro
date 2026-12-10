-- ============================================================================
--  OptiPaie PRO 1.61.0 — « Abonnements en ligne » in the admin console: what is sold, what is used, what it costs.
--  ADDITIVE. Nothing here can stop a customer's program: the desktop never reads these tables, and its licence never
--  contains the « online » option (resolveModules leaves it out of the signed token, 1.54.0). Only the online layer
--  (the « online » function) reads license_modules.enabled / seats / expires_at.
--  (0012 – 0014 were applied live on 2026-12-08 from the owner's private folder; this file follows them.)
--  Run in the SQL Editor of the licence project. Every function refuses anyone who is not in admin_users.
-- ============================================================================

-- ---- 1. One count per call of the « online » function (per calendar month, UTC). Service role only. --------------
create table if not exists online_usage (
  month     date   primary key,           -- first day of the month
  calls     bigint not null default 0,
  bytes_in  bigint not null default 0
);
alter table online_usage enable row level security;  -- no policy: only the function (service role) and definer RPCs
revoke all on online_usage from anon, authenticated;

create or replace function online_count(p_bytes int default 0)
returns void
language sql
security definer
set search_path = public
as $$
  insert into online_usage (month, calls, bytes_in)
  values (date_trunc('month', now())::date, 1, greatest(coalesce(p_bytes, 0), 0))
  on conflict (month) do update set calls = online_usage.calls + 1, bytes_in = online_usage.bytes_in + excluded.bytes_in;
$$;
revoke all on function online_count(int) from public, anon, authenticated;

-- ---- 2. The list: one line per customer who has (or had) the online option ---------------------------------------
create or replace function admin_online_subscriptions()
returns table (
  license_id     uuid,
  license_key    text,
  company_name   text,
  email          text,
  seats          int,
  expires_at     timestamptz,
  enabled        boolean,
  status         text,         -- active · soon · expired · suspended
  members        int,          -- places in use (users switched online)
  members_joined int,          -- of which a PC was let in
  last_seen      timestamptz,  -- the most recent connection of any of his online PCs
  storage_bytes  bigint,       -- his encrypted copies + waiting messages on the server
  sold_keys      int,          -- online keys made for him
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
         m.seats, m.expires_at, m.enabled,
         case when not m.enabled then 'suspended'
              when m.expires_at is not null and m.expires_at < now() then 'expired'
              when m.expires_at is not null and m.expires_at < now() + interval '30 days' then 'soon'
              else 'active' end,
         coalesce(x.members, 0), coalesce(x.joined, 0), x.last_seen,
         coalesce(x.bytes, 0),
         coalesce(k.n, 0), k.last
  from license_modules m
  join licenses l on l.id = m.license_id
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
    and (m.enabled or m.seats is not null or m.expires_at is not null)  -- a licence's « online » row that was never sold is not a subscription
  order by m.expires_at nulls last, l.company_name;
end;
$$;
revoke all on function admin_online_subscriptions() from public, anon;
grant execute on function admin_online_subscriptions() to authenticated;

-- ---- 3. One customer's online PCs (the server never knows their names: everything is encrypted on his PC) ------
create or replace function admin_online_members(p_license_key text)
returns table (place int, status text, switched_on timestamptz, last_seen timestamptz, copy_bytes bigint)
language plpgsql
stable
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query
  select (row_number() over (order by om.created_at, om.id))::int, om.status, om.created_at, om.last_seen_at,
         coalesce((select sum(length(b.data)) from online_blobs b where b.member_id = om.id), 0)::bigint
  from online_members om
  join online_workspaces w on w.id = om.workspace_id
  join licenses l on l.id = w.license_id
  where l.license_key = upper(p_license_key)
  order by om.created_at, om.id;
end;
$$;
revoke all on function admin_online_members(text) from public, anon;
grant execute on function admin_online_members(text) to authenticated;

-- ---- 4. Add places mid-term: more places, SAME end date. Only up, only on a running, not suspended subscription. --
create or replace function admin_online_set_seats(p_license_key text, p_seats int)
returns table (seats int, expires_at timestamptz)
language plpgsql
security definer
set search_path = public
as $$
declare
  v_lic licenses%rowtype;
  v_mod license_modules%rowtype;
  v_who text := coalesce((select u.email from auth.users u where u.id = auth.uid()), 'admin');
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  select * into v_lic from licenses where license_key = upper(p_license_key);
  if v_lic.id is null then raise exception 'Licence inconnue.'; end if;
  select * into v_mod from license_modules m where m.license_id = v_lic.id and m.module_key = 'online';
  if v_mod.license_id is null or not v_mod.enabled or (v_mod.expires_at is not null and v_mod.expires_at < now()) then
    raise exception 'Pas d''abonnement en cours pour cette licence : vendez ou renouvelez d''abord.';
  end if;
  if p_seats is null or p_seats <= coalesce(v_mod.seats, 0) or p_seats > 1000 then
    raise exception 'Le nouveau nombre de places doit être plus grand que l''actuel (%).', coalesce(v_mod.seats, 0);
  end if;
  update license_modules m set seats = p_seats where m.license_id = v_lic.id and m.module_key = 'online';
  insert into audit_log (admin_email, action, license_id, license_key, company_name, details)
  values (v_who, 'online.seats', v_lic.id, v_lic.license_key, v_lic.company_name,
          jsonb_build_object('from', v_mod.seats, 'to', p_seats, 'expires_at', v_mod.expires_at));
  return query select p_seats, v_mod.expires_at;
end;
$$;
revoke all on function admin_online_set_seats(text, int) from public, anon;
grant execute on function admin_online_set_seats(text, int) to authenticated;

-- ---- 5. Suspend for non-payment / resume. Only the online layer stops; the program and its licence never do. -------
create or replace function admin_online_suspend(p_license_key text, p_suspend boolean)
returns void
language plpgsql
security definer
set search_path = public
as $$
declare
  v_lic licenses%rowtype;
  v_mod license_modules%rowtype;
  v_who text := coalesce((select u.email from auth.users u where u.id = auth.uid()), 'admin');
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  select * into v_lic from licenses where license_key = upper(p_license_key);
  if v_lic.id is null then raise exception 'Licence inconnue.'; end if;
  select * into v_mod from license_modules m where m.license_id = v_lic.id and m.module_key = 'online';
  if v_mod.license_id is null then raise exception 'Cette licence n''a pas d''abonnement en ligne.'; end if;
  update license_modules m set enabled = not p_suspend where m.license_id = v_lic.id and m.module_key = 'online';
  insert into audit_log (admin_email, action, license_id, license_key, company_name, details)
  values (v_who, case when p_suspend then 'online.suspend' else 'online.resume' end, v_lic.id, v_lic.license_key, v_lic.company_name,
          jsonb_build_object('seats', v_mod.seats, 'expires_at', v_mod.expires_at));
end;
$$;
revoke all on function admin_online_suspend(text, boolean) from public, anon;
grant execute on function admin_online_suspend(text, boolean) to authenticated;

-- ---- 6. What the online layer costs this month, measured on the server -----------------------------------------
create or replace function admin_online_usage()
returns table (month date, calls bigint, bytes_in bigint, online_bytes bigint, database_bytes bigint, workspaces int, members int, counted_since date)
language plpgsql
stable
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query
  select date_trunc('month', now())::date,
         coalesce((select u.calls from online_usage u where u.month = date_trunc('month', now())::date), 0),
         coalesce((select u.bytes_in from online_usage u where u.month = date_trunc('month', now())::date), 0),
         (pg_total_relation_size('online_workspaces') + pg_total_relation_size('online_members')
          + pg_total_relation_size('online_messages') + pg_total_relation_size('online_blobs'))::bigint,
         pg_database_size(current_database())::bigint,
         (select count(*)::int from online_workspaces),
         (select count(*)::int from online_members),
         (select min(u.month) from online_usage u);
end;
$$;
revoke all on function admin_online_usage() from public, anon;
grant execute on function admin_online_usage() to authenticated;

-- ---- rollback -------------------------------------------------------------------------------------------------
-- drop function admin_online_usage(); drop function admin_online_suspend(text, boolean);
-- drop function admin_online_set_seats(text, int); drop function admin_online_members(text);
-- drop function admin_online_subscriptions(); drop function online_count(int); drop table online_usage;
