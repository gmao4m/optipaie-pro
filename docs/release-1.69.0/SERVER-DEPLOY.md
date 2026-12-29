# 1.69.0 — the server part: what changes, how it was checked, how to take it back

## What changes on the server

| Piece | Change | Old programs |
|---|---|---|
| Database | Migration `0018_online_changes.sql`: two NEW tables (`online_changes`, `online_leases`, row security on, no rule: only the function reads them) and one function `online_put` (closed to the public keys). No existing table, row, licence, key or subscription is touched. | never use these objects |
| Function `online` | `core.ts`: new operations `member.sync/push/pull/lease`, `host.sync/push/pull/lease`; `member.poll` adds `memberId` ONLY when the PC asks with `sync: 1`. `index.ts`: one `rpc` method and the order of `online_changes`. | every operation they use answers exactly as before (measured below) |
| Other functions (`activate`, `activate-module`, `validate`, `device-report`) | **not redeployed** | — |

The live code was read from the dashboard before the deploy: `index.ts` sha256 `ad6087b5…`, `core.ts` `27301a72…`, the same
as the private copy of 2026-12-19, so the rollback copy is exactly what ran before.

## Old clients unaffected (brief 4.1)

There is no hosted staging project; the staging is the real function code (`core.ts`) run by the local test server, the
same code the deployed function runs (`index.ts` only adapts it to the database).

1. **The 1.66.2 program's own online tests (49), old logic then new logic**: 49/49 passed on the old; on the new 48/49 on
   the first run, the one failure was the test's last line (a local file of « Retirer l'accès » still present: a file
   delete on the PC, no server call); rerun 3 times on the new logic: 3/3 passed, 2/2 on the old.
2. **Twin server, byte for byte**: every request of the same 49 tests was answered by the old logic (to the program) and
   by the new logic on a twin copy of the tables; both answers compared after hiding the times the server writes.
   Result: **499 request pairs compared (host.open, host.add, host.poll, host.put, host.approve, host.reset, host.close,
   host.remove, member.join, member.poll, member.get, member.send), 0 different.**

## Rollback (tested before production)

Time: about 2 minutes, in this order.

1. **Function** — Supabase dashboard → Edge Functions → `online` → Code: put back `core.ts` and `index.ts` from the private
   copy `licence-server-2026-12-19/functions/online/` (sha256 `27301a72…` and `ad6087b5…`) → « Deploy updates ».
   Tested: the 1.66.2 tests pass on the old logic (49/49) — that is the logic put back.
2. **Database** — SQL editor: `backend/supabase/rollback/0018_online_changes.rollback.sql` (drops the function and the two
   new tables, nothing else). Tested on Postgres 17 (PGlite) with every migration: the catalogue after the rollback is
   identical to the one before 0018, in 6 ms.
3. What a rollback loses: saves still waiting on the server between 1.69 PCs. They stay in both PCs' own change logs and
   are sent again when the server part comes back.

## Production, 2026-12-29

| Step | Result |
|---|---|
| Counts before | 875 licences, 7 activation keys (a test licence « TEST CLAUDE 1.69 » then added for the checks: 876) |
| Counts after (the test licence, its module, device and online workspace deleted, 2026-12-29 19:05) | **875 licences, 7 activation keys** — where they started; online workspaces 5, members 5, saves waiting 0, month leases 0 |
| Migration 0018 | 2 new tables, row security on both, 0 rules; the public keys cannot call `online_put` |
| Function `online` | deployed; live code read back: `index.ts` `6aa10a9d…`, `core.ts` `be250bec…` (the private 2026-12-29 copy) |
| Live calls that change nothing | an unknown operation → 400; a malformed `member.sync` → 400; `host.sync` from an unknown office → 403; a malformed `member.poll` → 400 |
| Row security check after the deploy, with its negative control | passed; the detail is kept with the private server files |
| A 1.66.2 program against the live server | its own online tests, real server, the test licence: 8/8 passed (sign-in and the allow, a save, the office closing, the section freed, the month run, roles, the 11-employee import with the office closed, an employee made by hand with his days and his advance) |
