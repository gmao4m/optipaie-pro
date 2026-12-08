-- 0011 — the licence tables are for the owner's admin accounts only (OptiPaie PRO 1.58.0).
--
-- WHAT WAS OPEN: 0002 / 0005 / 0006 gave every policy as `to authenticated using (true)`. But customers create an
-- account from the desktop app (/auth/v1/signup), so EVERY customer is `authenticated`: with the public key and
-- their own sign-in they could read, change or delete every licence, device, customer, activation key, update
-- and setting, read the audit log, and call generate_licenses / generate_module_keys / generate_online_key /
-- revoke_activation_key (security definer) — i.e. make themselves free licences.
--
-- WHAT THIS DOES (nothing else changes):
--   * every `authenticated using (true)` policy becomes `using (is_admin()) with check (is_admin())`;
--   * the public read of `updates` and `app_settings` (anon + authenticated, select only) is KEPT: the desktop
--     update check reads `updates` with the public key;
--   * the admin views run with the caller's rights (security_invoker), so the table rules apply to them too;
--   * the four admin functions keep their names and arguments, but refuse anyone who is not an admin.
-- The Edge Functions use the service role and are not affected. The desktop app never reads these tables.
--
-- ORDER: 0010 first, then put your account in admin_users (see 0010), THEN this file. It refuses to run while
-- admin_users is empty, so the owner can never lock himself out of the admin app.

do $$
begin
  if not exists (select 1 from admin_users) then
    raise exception 'admin_users is empty: add your admin account first (see 0010_device_reports.sql), then run 0011 again';
  end if;
end;
$$;

-- ---- tables -----------------------------------------------------------------------------------------------
drop policy if exists p_products_admin on products;
create policy p_products_admin on products for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_modules_admin on modules;
create policy p_modules_admin on modules for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_licenses_admin on licenses;
create policy p_licenses_admin on licenses for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_license_modules_admin on license_modules;
create policy p_license_modules_admin on license_modules for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_audit_read on audit_log;
create policy p_audit_read on audit_log for select to authenticated using (is_admin());

drop policy if exists p_customers_admin on customers;
create policy p_customers_admin on customers for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_devices_admin on devices;
create policy p_devices_admin on devices for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_activations_read on activations;
create policy p_activations_read on activations for select to authenticated using (is_admin());

drop policy if exists p_activation_keys_admin on activation_keys;
create policy p_activation_keys_admin on activation_keys for all to authenticated using (is_admin()) with check (is_admin());

-- updates / app_settings: public READ kept (p_updates_read, p_app_settings_read); WRITE for admins only.
drop policy if exists p_updates_admin on updates;
create policy p_updates_admin on updates for all to authenticated using (is_admin()) with check (is_admin());

drop policy if exists p_app_settings_admin on app_settings;
create policy p_app_settings_admin on app_settings for all to authenticated using (is_admin()) with check (is_admin());

-- ---- views: run with the caller's rights so the rules above apply (PostgreSQL 15+) -------------------------
alter view v_product_stats           set (security_invoker = true);
alter view v_module_activation_stats set (security_invoker = true);
alter view license_logs              set (security_invoker = true);
alter view module_permissions        set (security_invoker = true);
alter view v_admin_overview          set (security_invoker = true);

-- ---- admin functions: same name and arguments, admins only ------------------------------------------------
-- The original bodies are kept untouched under a private name; the public name becomes a guard in front of it.

alter function generate_licenses(int, text, text, text) rename to generate_licenses_unguarded;
revoke all on function generate_licenses_unguarded(int, text, text, text) from public, anon, authenticated;
create function generate_licenses(
  p_count       int,
  p_product_key text default 'payroll',
  p_notes       text default null,
  p_admin_email text default 'admin'
)
returns table (license_key text)
language plpgsql
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query select g.license_key from generate_licenses_unguarded(p_count, p_product_key, p_notes, p_admin_email) g;
end;
$$;
revoke all on function generate_licenses(int, text, text, text) from public, anon;
grant execute on function generate_licenses(int, text, text, text) to authenticated;

alter function generate_module_keys(text, text, int, timestamptz) rename to generate_module_keys_unguarded;
revoke all on function generate_module_keys_unguarded(text, text, int, timestamptz) from public, anon, authenticated;
create function generate_module_keys(
  p_license_key text,
  p_module_key  text,
  p_count       int,
  p_expires     timestamptz default null
)
returns table (key_code text)
language plpgsql
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query select g.key_code from generate_module_keys_unguarded(p_license_key, p_module_key, p_count, p_expires) g;
end;
$$;
revoke all on function generate_module_keys(text, text, int, timestamptz) from public, anon;
grant execute on function generate_module_keys(text, text, int, timestamptz) to authenticated;

alter function revoke_activation_key(uuid) rename to revoke_activation_key_unguarded;
revoke all on function revoke_activation_key_unguarded(uuid) from public, anon, authenticated;
create function revoke_activation_key(p_key_id uuid)
returns void
language plpgsql
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  perform revoke_activation_key_unguarded(p_key_id);
end;
$$;
revoke all on function revoke_activation_key(uuid) from public, anon;
grant execute on function revoke_activation_key(uuid) to authenticated;

alter function generate_online_key(text, int, int) rename to generate_online_key_unguarded;
revoke all on function generate_online_key_unguarded(text, int, int) from public, anon, authenticated;
create function generate_online_key(
  p_license_key text,
  p_seats       int,
  p_months      int default 12
)
returns table (key_code text)
language plpgsql
security definer
set search_path = public
as $$
begin
  if not is_admin() then raise exception 'not_allowed' using errcode = '42501'; end if;
  return query select g.key_code from generate_online_key_unguarded(p_license_key, p_seats, p_months) g;
end;
$$;
revoke all on function generate_online_key(text, int, int) from public, anon;
grant execute on function generate_online_key(text, int, int) to authenticated;

-- ---- rollback (only if the admin app misbehaves; this re-opens the hole) ----------------------------------
-- drop function generate_licenses(int,text,text,text);        alter function generate_licenses_unguarded(int,text,text,text) rename to generate_licenses;
-- drop function generate_module_keys(text,text,int,timestamptz); alter function generate_module_keys_unguarded(text,text,int,timestamptz) rename to generate_module_keys;
-- drop function revoke_activation_key(uuid);                   alter function revoke_activation_key_unguarded(uuid) rename to revoke_activation_key;
-- drop function generate_online_key(text,int,int);             alter function generate_online_key_unguarded(text,int,int) rename to generate_online_key;
-- (then re-grant execute to authenticated on the four, and re-run the policies of 0002/0005/0006)
