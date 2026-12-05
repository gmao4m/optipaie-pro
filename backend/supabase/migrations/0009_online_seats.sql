-- ============================================================================
--  OptiPaie PRO 1.55.0 — the online option is sold PER USER, per year.
--  Additive. The number of online users and the length of the subscription come from the key the customer
--  enters; no number is written in the program. The administrator's own PC is never counted.
--  Deploy order: this file FIRST (new columns, unused until then), then the functions (activate-module v6, online v2).
-- ============================================================================

-- What a key for the online subscription carries: N users for M months (null on the other modules' keys).
alter table activation_keys add column if not exists seats  int check (seats  is null or seats  between 1 and 1000);
alter table activation_keys add column if not exists months int check (months is null or months between 1 and 60);

-- What the licence has now: how many online users (expires_at already holds « until when »).
alter table license_modules add column if not exists seats int check (seats is null or seats between 1 and 1000);

-- ---- generate_online_key : one single-use key for N online users for M months (admin console) -------------
create or replace function generate_online_key(
  p_license_key text,
  p_seats       int,
  p_months      int default 12
)
returns table (key_code text)
language plpgsql
security definer
set search_path = public
as $$
declare
  v_license_id uuid;
  v_code       text;
begin
  select id into v_license_id from licenses where license_key = p_license_key;
  if v_license_id is null then
    raise exception 'Unknown license "%".', p_license_key;
  end if;
  if p_seats is null or p_seats < 1 or p_seats > 1000 then
    raise exception 'The number of online users must be between 1 and 1000.';
  end if;
  if p_months is null or p_months < 1 or p_months > 60 then
    raise exception 'The number of months must be between 1 and 60.';
  end if;

  loop
    v_code := 'MOD-' || gen_license_key();
    exit when not exists (select 1 from activation_keys a where a.key_code = v_code);
  end loop;

  insert into activation_keys (license_id, module_key, key_code, seats, months)
  values (v_license_id, 'online', v_code, p_seats, p_months);

  insert into audit_log (admin_email, action, license_id, license_key, details)
  values ('admin', 'module_key.generate', v_license_id, p_license_key,
          jsonb_build_object('module', 'online', 'key_code', v_code, 'seats', p_seats, 'months', p_months));

  key_code := v_code;
  return next;
end;
$$;

revoke all on function generate_online_key(text, int, int) from public, anon;
grant execute on function generate_online_key(text, int, int) to authenticated;
