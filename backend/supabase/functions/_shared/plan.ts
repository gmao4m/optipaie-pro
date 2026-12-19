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

// ---- 1.66.0: every key made on demand is a batch of its own: its places, until ITS date. Nothing a key carries ever extends
// places it did not pay for. What was sold the old way (the module row itself) is one more batch, with its own date.

export interface KeyRow { on_demand?: boolean | null; status?: string | null; seats?: number | null; seats_until?: string | null }

/**
 * Places end at 23:59:59 in Algiers; they are really closed at 04:00 in the morning after. Somebody still working at
 * midnight finishes what he is doing; nobody loses a save in the middle of it.
 */
export const GRACE_MS = 4 * 3_600_000;

/** seats = the places paid for now · until = the first end to come (null = none) · ending = how many end that day. */
export interface PlanNow { seats: number; until: string | null; ending: number; running: boolean }

export function planNow(row: PlanRow | null, keys: KeyRow[], now = new Date()): PlanNow {
  const all = keys.filter((k) => k.on_demand && k.status === "used" && Number(k.seats) >= 1 && k.seats_until)
    .map((k) => ({ seats: Number(k.seats), until: k.seats_until as string | null }));
  if (seatsOf(row)) all.push({ seats: seatsOf(row), until: row!.expires_at ?? null });
  const at = (u: string | null) => (u === null ? Infinity : new Date(u).getTime());
  const live = all.filter((b) => at(b.until) + GRACE_MS >= now.getTime());
  if (!live.length) { // all ended: the last of them, so that the customer reads what he had and when it ended
    const last = all.sort((a, b) => at(b.until) - at(a.until))[0];
    const same = last ? all.filter((b) => at(b.until) === at(last.until)).reduce((n, b) => n + b.seats, 0) : 0;
    return { seats: same, until: last?.until ?? null, ending: same, running: false };
  }
  const first = Math.min(...live.map((b) => at(b.until)));
  return {
    seats: live.reduce((n, b) => n + b.seats, 0),
    until: live.find((b) => at(b.until) === first)!.until,
    ending: first === Infinity ? 0 : live.filter((b) => at(b.until) === first).reduce((n, b) => n + b.seats, 0),
    running: true,
  };
}
