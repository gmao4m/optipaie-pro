# Licence server — the 1.58.0 server part (device reports + admin-only access)

Two migrations and one function. Nothing here is needed for the desktop app to work:
- before they are installed, a customer who presses « Envoyer » sees « Le rapport n'a pas pu partir… » once,
  and the report stays on their computer (`%LocalAppData%\OptiPaie PRO\device-reports`, Copy / Save buttons);
- the desktop app never reads the licence tables, so 0011 changes nothing for customers.

## Why 0011 matters (security)

Until 0011, every rule on the licence tables was `to authenticated using (true)`. Customers create an account from
the desktop app, so **any customer** could, with the public key and their own sign-in: read every licence,
customer and device; change or delete them; read the audit log; call `generate_licenses`,
`generate_module_keys`, `generate_online_key` (free licences and online seats) and `revoke_activation_key`;
publish a fake update. `backend/scripts/rls-check.mjs` reproduces this (16 failures without 0011) and proves
0011 closes it while the admin app keeps every action it uses (48 / 48 with 0011).

## Install, in this order

With the Supabase CLI logged into the **OptiPaie** account (the licence project, not another project):

```bash
supabase login
supabase link --project-ref <the OptiPaie licence project ref>
```

1. **SQL Editor → run `migrations/0010_device_reports.sql`** (device reports + the `admin_users` list).
2. **Put your admin account in the list** — SQL Editor, one line, with your own admin e-mail
   (it is deliberately NOT stored in this public repository):

   ```sql
   insert into admin_users (user_id) select id from auth.users where email = '<your admin e-mail>';
   select count(*) from admin_users;   -- must be 1 (or more)
   ```
3. **SQL Editor → run `migrations/0011_admin_only_access.sql`.** It refuses to run while `admin_users` is empty,
   so you cannot lock yourself out.
4. **Deploy the function:**

   ```bash
   supabase functions deploy device-report --no-verify-jwt --project-ref <ref>
   ```
5. **Check:** open OptiPaie PRO Admin, sign in, and open every section once (Tableau de bord, Licences, Appareils,
   Mises à jour, Rapports, Journal d'audit, 🖐 Rapports pointeuses). Each must load as before.

If a section fails after step 3, the rollback lines are at the end of `0011_admin_only_access.sql` (they re-open the
hole, so only as a stop-gap).

## Reading the device reports

**OptiPaie PRO Admin → 🖐 Rapports pointeuses.** Newest first; failures in red; click a row for the full detail
(every variant tried, in order, what came back, how long it took). Before step 4 the screen says calmly that the
server part is not installed yet.

What protects the reports table:
- RLS on, no policy for `anon` or `authenticated`: no customer can read or write it directly.
- Only the function (service role) inserts; only `admin_device_reports()` reads, and only for an account in
  `admin_users`.
- The function refuses bodies over 64 KB and keeps at most 30 reports per device per 24 h; it never logs the body.
