# 1.55.0: what is deployed on your server

**Done on 2026-12-05, on project bajiomgtkpdqyvgpigsc. Nothing is left for you to run.**

Order followed: the database part first (new columns, unused until the functions read them), then the functions.

| What | Version | Where the exact code is |
|---|---|---|
| Database: `activation_keys.seats` / `months`, `license_modules.seats`, function `generate_online_key` | `0009_online_seats.sql` | `backend/supabase/migrations/` |
| `activate-module` | 6 (= live 5 + plan keys) | `backend/supabase/deployed-snapshots/2026-12-05-v6-live/` |
| `online` | 2 (= live 1, the number read from the licence) | the same folder |
| `validate`, `activate` | unchanged (5) | the same folder |

Before deploying, the live `online` and `activate-module` were downloaded and compared with the saved version 5: identical.

**Version 6 of `activate-module`:** a key that carries a number of users and months (made by `generate_online_key`)
sets the number of online users and adds the months to the running end date, or starts today once ended. It is
accepted while the module is already active (that is a renewal). Every other module key behaves exactly as before.

**Version 2 of `online`:** no number in the code. The limit is the licence's `license_modules.seats`; the
administrator's PC is never counted. Adding one user too many is refused (`too_many_users`); a user beyond the number
is refused on every call (402 `too_many_users`); the office's PC receives `maxUsers` and `until`.

Checked after the deployment: a fresh test licence activated, its key for 3 users / 12 months gave « 3 users until
05/12/2027 23:59:59 Algiers », the same key a second time was refused (`key_used`), and the licence validates with the
same answer as before. The whole proof then ran on this server (part 4 of REPORT.md). Licences you sold are untouched:
93 active licences before and after; 92 devices, the same as after the 1.54.0 deployment (the 13 customer validations logged during the day all answered « ok »). The test licence was deleted with every line it left.

## Selling the option

See [ADMIN.md](ADMIN.md): a key for N users for 12 months, from either admin console. Price: N × 1 500 DZD per year.

## Going back

- Publishing an older program is safe: no change in the program's database (schema 51).
- Server back to version 5: in `backend/supabase/deployed-snapshots/README.md`. The new columns can stay (nothing
  reads them in version 5); the README has the lines to remove them as well.
- 1.54.0 programs (never published) would read the end date as before; with version 6 they see the number of the key.
