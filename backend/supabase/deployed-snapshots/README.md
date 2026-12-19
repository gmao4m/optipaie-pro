# What is actually deployed on the licence server (project bajiomgtkpdqyvgpigsc)

The live functions are NOT built from `backend/supabase/functions/` as-is: the live `_shared/license.ts`
is older than the repo (module resolution differs). Always diff against `supabase functions download`
before deploying, and deploy with `--no-verify-jwt` (clients send the non-JWT publishable key).

| Folder | What | Deployed |
|---|---|---|
| (owner's private folder) | What is live now. **It differs from this repository: never deploy from here or from the folders below**, always start from the live code | 2026-12-19 |
| `2026-12-05-v6-live/` | LIVE now: v5 + the online subscription sold per user (1.55.0). `activate-module` version 6: a key with `seats`/`months` (made by `generate_online_key`) sets the number of online users and ADDS the months to the running end date (or starts today once ended), even when the module is already active; other modules' keys unchanged. `online` version 2: no number in the code, the limit is `license_modules.seats` (admin PC never counted), `host.add` refuses `too_many_users`, users beyond the number get 402 `too_many_users`, `host.open`/`host.poll` return `maxUsers` and `until`. New `_shared/plan.ts` (pure). Migration `0009_online_seats.sql` deployed first (additive columns + `generate_online_key`). validate/activate unchanged | 2026-12-05 |
| `2026-12-05-v5-live/` | version 5 (validate, activate, activate-module = version 5, online = version 1): v4 + two changes only: `resolveModules` leaves the « online » module out of the module list (programs before 1.54.0 never see it), and activate-module accepts a renewal after the end date. Plus the new `online` function and migration `0008_online.sql` (one « online » module row, 4 tables, row security on, no policy: only the functions reach them) | 2026-12-05 |
| `2026-11-28-v4-live/` | version 4: no offline deadline for ANY licence (`graceUntil` always null); a dated licence stops at `expiresAt` | 2026-11-28 |
| `2026-11-27-v3-rollback/` | version 3: lifetime licences without a deadline, annual ones kept the 30-day grace | 2026-11-27 |
| `2026-11-27-v2-rollback/` | version 2: the 2026-08-05 code + server_error instead of a masked `unknown_product` | 2026-11-26 |

Rollback (from inside one of these folders' parent, with the folder copied to `supabase/functions/`):

    supabase functions deploy validate activate activate-module --project-ref bajiomgtkpdqyvgpigsc --no-verify-jwt --use-api

Rolling back from v6 to v5: deploy `activate-module online` from the v5 folder (with `_shared/plan.ts` no longer used).
The columns of `0009` may stay (nothing reads them in v5); to remove them as well:
`drop function generate_online_key(text,int,int); alter table activation_keys drop column seats, drop column months; alter table license_modules drop column seats;`

Rolling back to v4 leaves `online` deployed and its tables in place: harmless (nothing calls it without the module).
To remove the option completely as well: `supabase functions delete online --project-ref bajiomgtkpdqyvgpigsc`, then
`drop table online_blobs, online_messages, online_members, online_workspaces;` and
`delete from modules where key = 'online';` (after deleting any `license_modules` row of that module).
