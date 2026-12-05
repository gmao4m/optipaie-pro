// The online feature's server side (1.54.0): an encrypted mailbox, nothing more.
//
// The customer's PC encrypts everything before it arrives here and the key is inside the code the
// administrator sends himself, so this server stores blocks nobody here can read. It knows: which licence,
// how many online users (3), a hash of each user's token, a hash of the PC each one joined from, and when it
// was last seen. It never decides about data: the administrator's PC does.
//
// This file has NO Deno or Supabase import on purpose: the very same code runs in the deployed function
// (index.ts) and in the local test server (backend/scripts/online-dev-server.ts).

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

export const MAX_ONLINE_USERS = 3;
export const MODULE_KEY = "online";
const MAX_WAIT_MS = 50_000;
const MAX_BODY = 8_000_000; // one encrypted message or one snapshot part

const ok = (body: Row = {}): Reply => ({ status: 200, body });
const no = (status: number, error: string): Reply => ({ status, body: { error } });
const text = (v: unknown): string => (typeof v === "string" ? v.trim() : "");

async function sha(value: string): Promise<string> {
  const d = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value));
  return [...new Uint8Array(d)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

/** Waits (long poll) until `read` returns something, or the time is up. */
async function until<T>(wait: number, read: () => Promise<T | null>): Promise<T | null> {
  const end = Date.now() + Math.max(0, Math.min(wait || 0, MAX_WAIT_MS));
  for (;;) {
    const r = await read();
    if (r !== null || Date.now() >= end) return r;
    await sleep(300);
  }
}

/** The subscription: an active licence whose « online » module is switched on and not expired. */
async function subscription(db: Store, licenseId: string): Promise<string | null> {
  const lic = await db.one("licenses", { id: licenseId });
  if (!lic || lic.status !== "active") return "license_inactive";
  if (lic.expires_at && new Date(lic.expires_at).getTime() < Date.now()) return "license_inactive";
  const mod = await db.one("license_modules", { license_id: licenseId, module_key: MODULE_KEY });
  if (!mod || !mod.enabled) return "module_inactive";
  if (mod.expires_at && new Date(mod.expires_at).getTime() < Date.now()) return "subscription_ended";
  return null;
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
  const ended = await subscription(db, lic.id);
  if (ended) return no(402, ended);

  const hash = await sha(secret);
  const ws = await db.one("online_workspaces", { license_id: lic.id });
  if (ws && ws.host_hash === hash) return ok({ workspaceId: ws.id, maxUsers: MAX_ONLINE_USERS });
  // Another installation of the administrator's PC takes over: the old copy and its users are erased.
  if (ws) await db.remove("online_workspaces", { id: ws.id });
  const created = await db.insert("online_workspaces", { license_id: lic.id, host_hash: hash });
  return ok({ workspaceId: created.id, maxUsers: MAX_ONLINE_USERS });
}

async function host(db: Store, b: Row): Promise<{ ws?: Row; error?: Reply }> {
  const ws = await db.one("online_workspaces", { id: text(b.workspaceId) });
  if (!ws || ws.host_hash !== (await sha(text(b.hostSecret)))) return { error: no(403, "unknown_host") };
  return { ws };
}

async function memberOf(db: Store, ws: Row, id: unknown): Promise<Row | null> {
  return await db.one("online_members", { id: text(id), workspace_id: ws.id });
}

async function post(db: Store, ws: Row, memberId: string, up: boolean, body: unknown): Promise<boolean> {
  if (typeof body !== "string" || !body || body.length > MAX_BODY) return false;
  await db.insert("online_messages", { workspace_id: ws.id, member_id: memberId, up, body });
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

  const ended = await subscription(db, ws.license_id);
  if (ended) return no(402, ended);

  if (op === "host.add") {
    const tokenHash = text(b.tokenHash);
    if (tokenHash.length !== 64) return no(400, "invalid_request");
    const all = await db.list("online_members", { workspace_id: ws.id });
    const same = all.find((m) => m.token_hash === tokenHash);
    if (same) return ok({ memberId: same.id });
    if (all.length >= MAX_ONLINE_USERS) return no(409, "too_many_users");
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

  if (op === "host.send") {
    const m = await memberOf(db, ws, b.memberId);
    if (!m) return no(404, "unknown_member");
    return (await post(db, ws, m.id, false, b.body)) ? ok() : no(400, "invalid_request");
  }

  if (op === "host.poll") {
    const cursor = Number(b.cursor) || 0;
    if (cursor > 0) await db.remove("online_messages", { workspace_id: ws.id, up: true }, { column: "id", value: cursor + 1 });
    const found = await until(Number(b.wait), async () => {
      const m = await db.list("online_messages", { workspace_id: ws.id, up: true }, { after: cursor, limit: 50 });
      return m.length ? m : null;
    });
    const members = await db.list("online_members", { workspace_id: ws.id });
    return ok({
      messages: (found ?? []).map((m) => ({ id: m.id, memberId: m.member_id, body: m.body, age: Date.now() - new Date(m.created_at).getTime() })),
      members: members.map((m) => ({ id: m.id, status: m.status, deviceHash: m.device_hash, lastSeen: m.last_seen_at })),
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
  const ended = await subscription(db, ws.license_id);
  if (ended) return no(402, "subscription_ended");

  if (op === "member.join") {
    if (m.status === "active" && m.device_hash !== device) return no(409, "other_device");
    if (m.status !== "active") {
      await db.update("online_members", { id: m.id }, { status: "waiting", device_hash: device });
      if (!(await post(db, ws, m.id, true, b.body))) return no(400, "invalid_request");
    }
    return ok({ memberId: m.id, status: m.status === "active" ? "active" : "waiting" });
  }

  // From here on: only the PC the administrator allowed.
  if (m.device_hash !== device) return no(409, "other_device");

  if (op === "member.poll") {
    const cursor = Number(b.cursor) || 0, rev = Number(b.rev) || 0;
    await db.update("online_members", { id: m.id }, { last_seen_at: new Date().toISOString() });
    if (cursor > 0) await db.remove("online_messages", { member_id: m.id, up: false }, { column: "id", value: cursor + 1 });
    if (b.body && m.status === "active") await post(db, ws, m.id, true, b.body);
    const found = await until(Number(b.wait), async () => {
      const now = await db.one("online_members", { id: m.id });
      if (!now) return { gone: true } as Row;
      const list = await db.list("online_messages", { member_id: m.id, up: false }, { after: cursor, limit: 50 });
      return list.length || now.status !== m.status || now.status === "active" && Number(now.snapshot_rev) > rev ? ({ now, list } as Row) : null;
    });
    if (found?.gone) return no(403, "revoked");
    const now = found?.now ?? m;
    return ok({
      status: now.status, snapshotRev: Number(now.snapshot_rev) || 0, snapshotParts: Number(now.snapshot_parts) || 0,
      messages: (found?.list ?? []).map((x: Row) => ({ id: x.id, body: x.body })),
    });
  }

  if (m.status !== "active") return no(403, "not_allowed_yet");
  if (op === "member.send") return (await post(db, ws, m.id, true, b.body)) ? ok() : no(400, "invalid_request");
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
