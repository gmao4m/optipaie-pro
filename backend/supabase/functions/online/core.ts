// The online feature's server side (1.54.0): an encrypted mailbox, nothing more.
//
// The customer's PC encrypts everything before it arrives here and the key is inside the code the
// administrator sends himself, so this server stores blocks nobody here can read. It knows: which licence,
// how many online users its key allows (1.55.0: the number comes from the key, see _shared/plan.ts), a hash of each user's token, a hash of the PC each one joined from, and when it
// was last seen. It never decides about data: the administrator's PC does.
//
// Nobody asks it « anything new? » every few seconds: the PCs talk through Supabase's open connection
// (Realtime, encrypted too) and ring each other. This mailbox keeps only what must wait: a request to join,
// a save too big for the line, and what a user entered while the administrator's program was closed.
//
// This file has NO Deno or Supabase import on purpose (_shared/plan.ts is plain code too): the very same code runs in the deployed function
// (index.ts) and in the local test server (backend/scripts/online-dev-server.ts).

import { planNow } from "../_shared/plan.ts";

export type Row = Record<string, any>;

/** Five plain row operations: everything the mailbox needs from a database. */
export interface Store {
  one(table: string, match: Row): Promise<Row | null>;
  list(table: string, match: Row, opts?: { after?: number; limit?: number }): Promise<Row[]>;
  insert(table: string, row: Row): Promise<Row>;
  update(table: string, match: Row, patch: Row): Promise<number>;
  remove(table: string, match: Row, below?: { column: string; value: number }): Promise<void>;
}

export interface Reply { status: number; body: Row }

export const MODULE_KEY = "online";
const MAX_BODY = 8_000_000; // one encrypted message or one snapshot part

const ok = (body: Row = {}): Reply => ({ status: 200, body });
const no = (status: number, error: string): Reply => ({ status, body: { error } });
const text = (v: unknown): string => (typeof v === "string" ? v.trim() : "");

async function sha(value: string): Promise<string> {
  const d = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value));
  return [...new Uint8Array(d)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

interface Plan { error: string | null; seats: number; until: string | null; ending: number }

/** The subscription: an active licence whose « online » module is switched on and not expired, and its plan. */
async function subscription(db: Store, licenseId: string): Promise<Plan> {
  const lic = await db.one("licenses", { id: licenseId });
  const none = (error: string): Plan => ({ error, seats: 0, until: null, ending: 0 });
  if (!lic || lic.status !== "active") return none("license_inactive");
  if (lic.expires_at && new Date(lic.expires_at).getTime() < Date.now()) return none("license_inactive");
  const mod = await db.one("license_modules", { license_id: licenseId, module_key: MODULE_KEY });
  if (!mod || !mod.enabled) return none("module_inactive");
  // 1.66.0: the places sold the old way (the row itself) and each key made on demand, every one until its own date.
  const keys = await db.list("activation_keys", { license_id: licenseId, module_key: MODULE_KEY, on_demand: true, status: "used" });
  const now = planNow(mod, keys);
  return { seats: now.seats, until: now.until, ending: now.ending, error: now.running ? null : "subscription_ended" };
}

/** What the administrator's PC shows: « 2 sur 4 — les 2 premiers jusqu'au 19/06/2027 ». « until » = the first end to come. */
const shown = (p: Plan) => ({ maxUsers: p.seats, until: p.until, ending: p.ending });

/** The members in the order they were switched on: the first ones within the number of the key may work. */
function ordered(all: Row[]): Row[] {
  return [...all].sort((a, b) => String(a.created_at).localeCompare(String(b.created_at)) || String(a.id).localeCompare(String(b.id)));
}

async function hostOpen(db: Store, b: Row): Promise<Reply> {
  const secret = text(b.hostSecret);
  if (secret.length < 32) return no(400, "invalid_request");
  const product = await db.one("products", { key: text(b.productKey) });
  if (!product) return no(400, "unknown_product");
  const lic = await db.one("licenses", { license_key: text(b.licenseKey).toUpperCase() });
  if (!lic || lic.product_id !== product.id) return no(404, "invalid_key");
  const device = await db.one("devices", { license_id: lic.id, device_id: text(b.deviceId), is_active: true });
  if (!device) return no(409, "device_mismatch");
  const plan = await subscription(db, lic.id);
  if (plan.error) return no(402, plan.error);

  const hash = await sha(secret);
  const ws = await db.one("online_workspaces", { license_id: lic.id });
  if (ws && ws.host_hash === hash) return ok({ workspaceId: ws.id, ...shown(plan) });
  // Another installation of the administrator's PC takes over: the old copy and its users are erased.
  if (ws) await db.remove("online_workspaces", { id: ws.id });
  const created = await db.insert("online_workspaces", { license_id: lic.id, host_hash: hash });
  return ok({ workspaceId: created.id, ...shown(plan) });
}

async function host(db: Store, b: Row): Promise<{ ws?: Row; error?: Reply }> {
  const ws = await db.one("online_workspaces", { id: text(b.workspaceId) });
  if (!ws || ws.host_hash !== (await sha(text(b.hostSecret)))) return { error: no(403, "unknown_host") };
  return { ws };
}

async function memberOf(db: Store, ws: Row, id: unknown): Promise<Row | null> {
  return await db.one("online_members", { id: text(id), workspace_id: ws.id });
}

async function post(db: Store, ws: Row, memberId: string, body: unknown, kept = false): Promise<boolean> {
  if (typeof body !== "string" || !body || body.length > MAX_BODY) return false;
  const m = await db.insert("online_messages", { workspace_id: ws.id, member_id: memberId, kept, body });
  // What he entered while the office is closed is one list: the new one takes the place of the old one.
  if (kept) await db.remove("online_messages", { member_id: memberId, kept: true }, { column: "id", value: m.id });
  return true;
}

async function hostOp(db: Store, op: string, b: Row): Promise<Reply> {
  const { ws, error } = await host(db, b);
  if (!ws) return error!;

  if (op === "host.close") { // turning the option off deletes the whole cloud copy (cascade)
    await db.remove("online_workspaces", { id: ws.id });
    return ok();
  }
  // Removing an access must work even after the subscription lapsed.
  if (op === "host.remove") {
    const m = await memberOf(db, ws, b.memberId);
    if (m) await db.remove("online_members", { id: m.id });
    return ok();
  }

  const plan = await subscription(db, ws.license_id);
  if (plan.error) return no(402, plan.error);

  if (op === "host.add") {
    const tokenHash = text(b.tokenHash);
    if (tokenHash.length !== 64) return no(400, "invalid_request");
    const all = await db.list("online_members", { workspace_id: ws.id });
    const same = all.find((m) => m.token_hash === tokenHash);
    if (same) return ok({ memberId: same.id });
    if (all.length >= plan.seats) return no(409, "too_many_users"); // switching one off frees his place at once
    const m = await db.insert("online_members", { workspace_id: ws.id, token_hash: tokenHash, status: "new" });
    return ok({ memberId: m.id });
  }

  if (op === "host.approve" || op === "host.reset") {
    const m = await memberOf(db, ws, b.memberId);
    if (!m) return no(404, "unknown_member");
    if (op === "host.reset") {
      await db.update("online_members", { id: m.id }, { status: "new", device_hash: null, snapshot_rev: 0 });
      await db.remove("online_blobs", { member_id: m.id });
      return ok();
    }
    // Only the PC that is waiting can be let in (a later request from another PC changes the hash).
    const n = await db.update("online_members", { id: m.id, status: "waiting", device_hash: text(b.deviceHash) }, { status: "active" });
    return n === 1 ? ok() : no(409, "request_changed");
  }

  if (op === "host.put") { // one part of an encrypted copy; the last part publishes it
    const m = await memberOf(db, ws, b.memberId);
    if (!m) return no(404, "unknown_member");
    const rev = Number(b.rev), part = Number(b.part), parts = Number(b.parts);
    if (!(rev > 0) || !(part >= 0) || !(parts > part) || typeof b.data !== "string" || b.data.length > MAX_BODY) return no(400, "invalid_request");
    await db.remove("online_blobs", { member_id: m.id, rev, part }); // a part sent again after a cut
    await db.insert("online_blobs", { member_id: m.id, rev, part, data: b.data });
    if (part === parts - 1) {
      await db.update("online_members", { id: m.id }, { snapshot_rev: rev, snapshot_parts: parts });
      await db.remove("online_blobs", { member_id: m.id }, { column: "rev", value: rev });
    }
    return ok();
  }

  if (op === "host.poll") {
    const cursor = Number(b.cursor) || 0;
    if (cursor > 0) await db.remove("online_messages", { workspace_id: ws.id }, { column: "id", value: cursor + 1 });
    const found = await db.list("online_messages", { workspace_id: ws.id }, { after: cursor, limit: 50 });
    const members = await db.list("online_members", { workspace_id: ws.id });
    return ok({
      ...shown(plan),
      messages: found.map((m) => ({ id: m.id, memberId: m.member_id, body: m.body })),
      members: members.map((m) => ({ id: m.id, status: m.status, deviceHash: m.device_hash, lastSeen: m.last_seen_at, rev: Number(m.snapshot_rev) || 0 })),
    });
  }
  return no(400, "unknown_op");
}

async function memberOp(db: Store, op: string, b: Row): Promise<Reply> {
  const token = text(b.token), device = text(b.deviceHash);
  if (token.length < 32 || device.length < 16) return no(400, "invalid_request");
  const m = await db.one("online_members", { token_hash: await sha(token) });
  if (!m) return no(403, "revoked"); // deleted by the administrator, or the option was turned off
  const ws = await db.one("online_workspaces", { id: m.workspace_id });
  if (!ws) return no(403, "revoked");
  const plan = await subscription(db, ws.license_id);
  if (plan.error) return no(402, "subscription_ended");
  // A renewal for fewer users: the last ones switched on wait until the administrator frees places.
  const rank = ordered(await db.list("online_members", { workspace_id: ws.id })).findIndex((x) => x.id === m.id);
  if (rank >= plan.seats) return no(402, "too_many_users");

  if (op === "member.join") {
    if (m.status === "active" && m.device_hash !== device) return no(409, "other_device");
    if (m.status !== "active") {
      await db.update("online_members", { id: m.id }, { status: "waiting", device_hash: device });
      if (!(await post(db, ws, m.id, b.body))) return no(400, "invalid_request");
    }
    return ok({ memberId: m.id, status: m.status === "active" ? "active" : "waiting" });
  }

  // From here on: only the PC the administrator allowed.
  if (m.device_hash !== device) return no(409, "other_device");

  if (op === "member.poll") {
    await db.update("online_members", { id: m.id }, { last_seen_at: new Date().toISOString() });
    return ok({ status: m.status, snapshotRev: Number(m.snapshot_rev) || 0, snapshotParts: Number(m.snapshot_parts) || 0 });
  }

  if (m.status !== "active") return no(403, "not_allowed_yet");
  if (op === "member.send") return (await post(db, ws, m.id, b.body, b.kept === true)) ? ok() : no(400, "invalid_request");
  if (op === "member.get") {
    const blob = await db.one("online_blobs", { member_id: m.id, rev: Number(b.rev), part: Number(b.part) });
    return blob ? ok({ data: blob.data }) : no(404, "replaced");
  }
  return no(400, "unknown_op");
}

export async function handle(db: Store, b: Row): Promise<Reply> {
  const op = text(b?.op);
  if (op === "host.open") return await hostOpen(db, b);
  if (op.startsWith("host.")) return await hostOp(db, op, b);
  if (op.startsWith("member.")) return await memberOp(db, op, b);
  return no(400, "unknown_op");
}
