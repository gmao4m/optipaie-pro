# 1.54.0: turning the online option on, on your server

Nothing here is done yet. The server part was run on this PC with a test database, never on Supabase. Do these
steps **before** you publish the program, in this order.

1. Deploy the functions first. They keep « online » out of the licences you already sold.

   ```powershell
   supabase functions deploy activate --no-verify-jwt
   ```
   ```powershell
   supabase functions deploy validate --no-verify-jwt
   ```
   ```powershell
   supabase functions deploy activate-module --no-verify-jwt
   ```
   ```powershell
   supabase functions deploy online --no-verify-jwt
   ```
   Use the same options as your previous deployments if they differ.

2. Run `backend/supabase/migrations/0008_online.sql` in the SQL editor. It only adds: one module and four tables.

3. Use the new admin console (`admin/index.html`; the installed « OptiPaie PRO Admin » must be rebuilt to have it).
   Open the customer's licence, choose « Utilisateurs en ligne », **set the date** (it is the end of the subscription)
   and generate the key. Without a date the subscription never ends.

4. Try it with one test licence and a second PC before any customer.

## What it costs on the server

Measured with three PCs open and idle: **40 small calls a minute**, so about 20 per online user. With 8 hours a day and
22 days, that is about 210 000 calls a month for one online user. Compare with your Supabase plan before you set the
price. The database also receives short readings while a PC is waiting (about 10 a second for a customer with one
online user).

## Going back

Publishing an older version is safe: no database change (schema 51), and the option's files are ignored by 1.53.0.
To erase everything on the server: `delete from online_workspaces;`
