-- 0010 — device reports (OptiPaie PRO 1.58.0).
-- One row per « Envoyer » pressed by a customer after a fingerprint-device attempt.
-- The report body holds NO employee data (the desktop masks device names and never reads the payroll database
-- into it); it is still kept away from every customer:
--   * RLS is ON and there is NO policy for anon or authenticated → nobody reads or writes the table directly;
--   * the « device-report » Edge Function inserts with the service role;
--   * the admin app reads through admin_device_reports(), which checks is_admin(): the caller's account must be
--     in admin_users (seeded by the owner by hand, never in this public repository).

create table if not exists device_reports (
  id           bigint generated always as identity primary key,
  report_id    text not null,
  received_at  timestamptz not null default now(),
  license_id   uuid references licenses(id) on delete set null,
  device_id    text,
  app_version  text,
  kind         text,
  worked       boolean not null default false,
  outcome      text,
  model        text,
  variant      text,
  report       jsonb not null,
  unique (report_id)
);
create index if not exists ix_device_reports_received on device_reports (received_at desc);
create index if not exists ix_device_reports_device on device_reports (device_id, received_at desc);
alter table device_reports enable row level security;
revoke all on device_reports from anon, authenticated;

-- The owner's admin accounts, by account id (auth.users.id). Seeded by hand in the SQL Editor:
--   insert into admin_users (user_id) select id from auth.users where email = '<your admin e-mail>';
-- 0011 uses the same list to close the licence tables to every other signed-in account.
create table if not exists admin_users (
  user_id  uuid primary key references auth.users (id) on delete cascade,
  added_at timestamptz not null default now()
);
alter table admin_users enable row level security;
revoke all on admin_users from anon, authenticated;

create or replace function is_admin()
returns boolean
language sql
stable
security definer
set search_path = public
as $$
  select auth.uid() is not null and exists (select 1 from admin_users a where a.user_id = auth.uid());
$$;
revoke all on function is_admin() from public, anon;
grant execute on function is_admin() to authenticated;

create or replace function admin_device_reports(p_limit int default 200, p_before bigint default null)
returns table (
  id bigint, report_id text, received_at timestamptz, company_name text, license_key text,
  device_id text, app_version text, kind text, worked boolean, outcome text, model text, variant text, report jsonb
)
language plpgsql
security definer
set search_path = public
as $$
begin
  if not is_admin() then
    raise exception 'not_allowed' using errcode = '42501';
  end if;
  return query
    select d.id, d.report_id, d.received_at, l.company_name, l.license_key,
           d.device_id, d.app_version, d.kind, d.worked, d.outcome, d.model, d.variant, d.report
    from device_reports d
    left join licenses l on l.id = d.license_id
    where p_before is null or d.id < p_before
    order by d.received_at desc, d.id desc
    limit greatest(1, least(coalesce(p_limit, 200), 500));
end;
$$;
revoke all on function admin_device_reports(int, bigint) from public, anon;
grant execute on function admin_device_reports(int, bigint) to authenticated;
