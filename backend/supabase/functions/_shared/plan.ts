// The online subscription's plan (1.55.0): how many online users, and until when. No number lives in the code:
// both come from the key the customer enters. The administrator's own PC is never counted.
//
// Pure functions, no Deno or Supabase import: the same code runs in activate-module, in the online function and in
// the local test server.

/** What a subscription key for online users carries. A key without months is an old-style module key. */
export interface PlanKey { seats?: number | null; months?: number | null }

/** The licence's « online » module row as it is now (or null). */
export interface PlanRow { enabled?: boolean | null; expires_at?: string | null; seats?: number | null }

const ALGIERS_MS = 3_600_000; // UTC+1 all year, no summer time

/** The Algiers calendar day of an instant: [year, month 0-11, day]. */
function algiersDay(t: Date): [number, number, number] {
  const a = new Date(t.getTime() + ALGIERS_MS);
  return [a.getUTCFullYear(), a.getUTCMonth(), a.getUTCDate()];
}

/** 23:59:59 in Algiers on that day: « jusqu'au 05/12/2027 » holds the whole of that day. */
function endOf(y: number, m: number, d: number): string {
  return new Date(Date.UTC(y, m, d, 23, 59, 59) - ALGIERS_MS).toISOString();
}

/** True while the subscription runs (an end date in the future; no end date = no end). */
export function running(row: PlanRow | null, now = new Date()): boolean {
  return !!row?.enabled && (!row.expires_at || new Date(row.expires_at).getTime() >= now.getTime());
}

/**
 * Entering a key: the months are ADDED to the end date while the subscription still runs (a renewal entered 30 days
 * early loses nothing), or start today once it has ended. The number of users becomes the key's. Nothing else changes:
 * the users and their copies stay, nobody joins again.
 */
export function renewed(row: PlanRow | null, key: PlanKey, now = new Date()): { expires_at: string; seats: number } {
  const months = Number(key.months), seats = Number(key.seats);
  if (!(months >= 1) || !(seats >= 1)) throw new Error("not an online plan key");
  const from = running(row, now) && row!.expires_at ? new Date(row!.expires_at) : now;
  const [y, m, d] = algiersDay(from);
  const last = new Date(Date.UTC(y, m + months + 1, 0)).getUTCDate(); // 31 January + 1 month = 28/29 February
  return { expires_at: endOf(y, m + months, Math.min(d, last)), seats };
}

/** How many online users the module allows: the number the key carried. None written = none allowed. */
export function seatsOf(row: PlanRow | null): number {
  const n = Number(row?.seats);
  return n >= 1 ? Math.floor(n) : 0;
}
