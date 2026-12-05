# 1.54.0: what is deployed on your server

**Done on 2026-12-05, on project bajiomgtkpdqyvgpigsc. Nothing is left for you to run.**

| What | Version | Where the exact code is |
|---|---|---|
| `validate`, `activate`, `activate-module` | 5 (= live 4 + two changes) | `backend/supabase/deployed-snapshots/2026-12-05-v5-live/` |
| `online` (new) | 1 | the same folder |
| Database: one « online » module, four tables (row security on, no access for the public key) | `0008_online.sql` | `backend/supabase/migrations/` |

The two changes in version 5: the « online » module is left out of the module list (programs before 1.54.0 never see
it), and a subscription can be renewed after its end date.

Checked after the deployment: a licence validates with the same answer as before; 93 active licences and 92 devices
before and after; the four tables return nothing to the public key and refuse its writes. The test licence used for the
proof was deleted with every line it left.

## Cost

Nothing until a customer has the subscription. Then about 1 500 function calls and, for 100 saves a day, about 46 000
Realtime messages a month per online user. Details and examples: `REPORT.md`, part 1.

## Selling the option

The customer's key is generated as for any module, in the admin console (`admin/index.html`), module « Utilisateurs en
ligne ». **Set the end date**: it is the end of the subscription. Without a date it never ends.

## Going back

- Publishing an older program is safe: no database change (schema 51); the option's files are ignored by 1.53.0.
- Server back to version 4: in `deployed-snapshots/README.md`. The `online` function and its tables can stay: nothing
  uses them without the module. To remove them too: the same README.
