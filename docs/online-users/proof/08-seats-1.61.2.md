# 1.61.2 — the number of online places survives deleting and re-adding the subscription line

**The fault (seen in 1.61.1):** the places and the end date lived only on the licence's « online » line
(`license_modules`). Deleting that line by hand and adding it back brought it back with no places: the admin console
showed « 2 sur 0 » (two users connected, zero sold). Users were not cut, but the count was wrong.

**The fix (server only, `backend/supabase/migrations/0016_online_seats_kept.sql`, applied live on 2026-12-11):**
- a second copy of the places and the end date, `online_seats_kept` (one line per licence, closed to everyone: no
  policy, revoked from anon/authenticated, written only by the two triggers);
- every time the « online » line gets places or an end date, the copy follows (`online_seats_keep`, after insert/update);
- when an « online » line is ADDED for a licence that has none, any missing places / end date are filled from the copy
  (`online_seats_restore`, before insert). An existing line is never touched; a value written on the line always wins.
- The desktop program reads neither table: nothing here can stop a customer's program.

**Repair of lines already wrong:** the query at the end of the migration lists « online » lines with no places. Live
result on 2026-12-11: **none**. The only other online subscription (not mine, not touched) already had its places.

**Proof, on my own test licence `3b08bc30…` only (deleted at the end of the work):**

| Step | Screen |
|---|---|
| 1. Places set to 5, end 2027-12-11 | ![](img/seats-1-set-5.png) |
| 2. The « online » line deleted (1 row deleted; the copy still says 5) | ![](img/seats-2-deleted.png) |
| 3. Line added back with NO places and NO date given → it reads 5 places, end 2027-12-11 | ![](img/seats-3-readded-5.png) |

Only the test licence was written to. The real licences' fingerprint (licences / modules / devices / keys) is compared with `00-baseline.txt` once the test licence is deleted, at the end of the 1.62.0 work; the result is in `docs/release-1.62.0/REPORT.md`.
