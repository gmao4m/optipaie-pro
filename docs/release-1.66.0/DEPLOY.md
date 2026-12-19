# 1.66.0 — the server part of the online keys

Licence project `bajiomgtkpdqyvgpigsc`. Nothing here changes a licence, a module, a device or an existing key.

1. **Before:** the fingerprints (licences, modules, devices, keys; without the « last seen » dates, which move by themselves).
2. **SQL:** `backend/supabase/migrations/0017_online_keys_on_demand.sql` in the SQL Editor. Fingerprints again: identical.
3. **Functions**, from the owner's private folder (`licence-server-2026-12-19`: the LIVE code of 2026-12-08 plus this change), JWT check off as today: **`online` first, then `activate-module`**.
   `activate` and `validate` are not redeployed. Never from this public repository: the live functions differ from it.
   `online` before `activate-module`: a key must never be accepted while the function that counts the places does not know it.
4. **After:** the fingerprints again, then one real key made, typed and cancelled.

**The rule (1.66.0):** every key has its own places and its own date (`activation_keys.seats_until`); nothing a key carries extends
places it did not pay for. What was sold the old way stays on its own row with its own date. Places close at 04:00 (Algiers) after
their last day. When there are fewer places than users, the last ones switched on wait; they read and print, and cannot save.

**Going back:** deploy `online` and `activate-module` from the private folder `licence-server-2026-12-08`, then the rollback lines at the end of the SQL file.
Keys already typed are then counted by nobody: only go back before the first real key is sold.

**Older programs (1.55 to 1.65)** accept the new keys too. They show the total and the FIRST end date; the « les 2 premiers »
wording, the warning and the « this is your licence key » sentence need 1.66.0.
