// LOCAL TEST SERVER for the online feature. Runs the real server logic (core.ts) on memory tables.
//   node backend/scripts/online-dev-server.ts 8791
// It also plays activate-module for test keys « TEST-ONLINE-<users>-<months> » with the real rule (_shared/plan.ts),
// so the whole path can be exercised offline. « TEST-ONLINE » alone = 3 users, 12 months.
// Never deployed. Control (tests only): POST /control
//   {"subscription":"on|off|ended","seats":3,"until":"<ISO>","down":true|false,"silent":true|false}
// "silent": a connection that closes is NOT announced as gone, as the real server sometimes does (sleep, cable, Wi-Fi).
import http from "node:http";
import crypto from "node:crypto";
import type { Duplex } from "node:stream";
import { handle, type Row, type Store } from "../supabase/functions/online/core.ts";
import { renewed } from "../supabase/functions/_shared/plan.ts";

const port = Number(process.argv[2] ?? 8791);
const t: Record<string, Row[]> = {
  products: [{ id: "p1", key: "payroll" }],
  licenses: [{ id: "l1", product_id: "p1", license_key: "PAY-TEST-TEST-TEST", status: "active", expires_at: null }],
  devices: [], license_modules: [],
  online_workspaces: [], online_members: [], online_messages: [], online_blobs: [],
};
const defaults: Record<string, Row> = { online_members: { device_hash: null, snapshot_rev: 0, snapshot_parts: 0, last_seen_at: null } };
const ops: Record<string, number> = {};
let nextId = 1, calls = 0, down = false, bytesIn = 0, silent = false;
const seen: string[] = []; // every body received, to prove no readable customer data arrives

const hit = (r: Row, m: Row) => Object.keys(m).every((k) => r[k] === m[k]);
const db: Store = {
  async one(n, m) {
    if (n === "devices") return { id: "d1", ...m };
    if (n === "licenses" && m.license_key) return { ...t.licenses[0] }; // any test licence
    const r = t[n].find((x) => hit(x, m));
    return r ? { ...r } : null;
  },
  async list(n, m, o) { let r = t[n].filter((x) => hit(x, m) && (o?.after === undefined || x.id > o.after)); if (o?.limit) r = r.slice(0, o.limit); return r.map((x) => ({ ...x })); },
  async insert(n, row) { const big = n === "online_messages" || n === "online_blobs"; const r = { id: big ? nextId++ : crypto.randomUUID(), created_at: new Date().toISOString(), ...defaults[n], ...row }; t[n].push(r); return { ...r }; },
  async update(n, m, p) { const r = t[n].filter((x) => hit(x, m)); r.forEach((x) => Object.assign(x, p)); return r.length; },
  async remove(n, m, b) {
    const gone = t[n].filter((x) => hit(x, m) && (!b || x[b.column] < b.value));
    t[n] = t[n].filter((x) => !gone.includes(x));
    for (const g of gone) { // the foreign keys' ON DELETE CASCADE
      if (n === "online_workspaces") await db.remove("online_members", { workspace_id: g.id });
      if (n === "online_members") { await db.remove("online_messages", { member_id: g.id }); await db.remove("online_blobs", { member_id: g.id }); }
    }
  },
};
const subscribe = (how: string, seats?: number, until?: string | null) => {
  const was = t.license_modules[0];
  t.license_modules = how === "off" ? [] : [{
    license_id: "l1", module_key: "online", enabled: true, seats: seats ?? was?.seats ?? 3,
    expires_at: how === "ended" ? "2020-01-01T00:00:00Z" : until !== undefined ? until : was && how === "keep" ? was.expires_at : null,
  }];
};

// ---- Supabase's open connection (Realtime, protocol 1.0.0), as far as the program uses it: channels, presence, broadcast.
let messages = 0;
const peers = new Set<{ sock: Duplex; topics: Map<string, { key: string; ref: string | null }>; send: (topic: string, event: string, payload: unknown, ref?: string | null) => void }>();
function upgrade(req: http.IncomingMessage, sock: Duplex) {
  if (down) return sock.destroy();
  const accept = crypto.createHash("sha1").update(req.headers["sec-websocket-key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").digest("base64");
  sock.write("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
  const me = {
    sock, topics: new Map<string, { key: string; ref: string | null }>(),
    send(topic: string, event: string, payload: unknown, ref: string | null = null) {
      const d = Buffer.from(JSON.stringify({ ref, event, payload, topic }));
      const h = d.length < 126 ? Buffer.from([0x81, d.length]) : d.length < 65536 ? Buffer.from([0x81, 126, d.length >> 8, d.length & 255]) : Buffer.alloc(10);
      if (d.length >= 65536) { h[0] = 0x81; h[1] = 127; h.writeBigUInt64BE(BigInt(d.length), 2); }
      sock.write(Buffer.concat([h, d]));
    },
  };
  peers.add(me);
  const on = (topic: string) => [...peers].filter((p) => p.topics.has(topic));
  const diff = (topic: string, kind: "joins" | "leaves", key: string, ref: string) => {
    for (const p of on(topic)) p.send(topic, "presence_diff", { joins: {}, leaves: {}, [kind]: { [key]: { metas: [{ phx_ref: ref }] } } });
  };
  const leave = (topic: string) => { const t = me.topics.get(topic); me.topics.delete(topic); if (t?.ref) diff(topic, "leaves", t.key, t.ref); };
  let buf = Buffer.alloc(0), part = Buffer.alloc(0);
  sock.on("error", () => {});
  sock.on("close", () => { if (!silent) for (const t of [...me.topics.keys()]) leave(t); peers.delete(me); });
  sock.on("data", (d: Buffer) => {
    buf = Buffer.concat([buf, d]);
    for (;;) {
      if (buf.length < 2) return;
      let n = buf[1] & 127, at = 2;
      if (n === 126) { if (buf.length < 4) return; n = buf.readUInt16BE(2); at = 4; } else if (n === 127) { if (buf.length < 10) return; n = Number(buf.readBigUInt64BE(2)); at = 10; }
      if (buf.length < at + 4 + n) return;
      const mask = buf.subarray(at, at + 4), data = Buffer.from(buf.subarray(at + 4, at + 4 + n)), op = buf[0] & 15, fin = buf[0] & 128;
      for (let i = 0; i < n; i++) data[i] ^= mask[i & 3];
      buf = buf.subarray(at + 4 + n);
      if (op === 8) return sock.end();
      if (op > 8) continue;
      part = Buffer.concat([part, data]);
      if (!fin) continue;
      const m = JSON.parse(part.toString()); part = Buffer.alloc(0);
      if (m.event === "phx_join") {
        me.topics.set(m.topic, { key: m.payload.config.presence.key, ref: null });
        me.send(m.topic, "phx_reply", { status: "ok", response: { postgres_changes: [] } }, m.ref);
        const state: Row = {};
        for (const p of on(m.topic)) { const t = p.topics.get(m.topic)!; if (t.ref) (state[t.key] ??= { metas: [] }).metas.push({ phx_ref: t.ref }); }
        me.send(m.topic, "presence_state", state);
      } else if (m.event === "presence") { const t = me.topics.get(m.topic); if (t) { t.ref = crypto.randomUUID(); diff(m.topic, "joins", t.key, t.ref); } }
      else if (m.event === "phx_leave") leave(m.topic);
      else if (m.event === "broadcast") { // billed as one message sent + one per PC that receives it
        seen.push(JSON.stringify(m)); messages++;
        for (const p of on(m.topic)) if (p !== me) { messages++; p.send(m.topic, "broadcast", m.payload); }
      } else me.send(m.topic, "phx_reply", { status: "ok", response: {} }, m.ref);
    }
  });
}

http.createServer((req, res) => {
  let raw = "";
  req.on("data", (c) => (raw += c));
  req.on("end", async () => {
    const send = (status: number, body: unknown) => { res.writeHead(status, { "Content-Type": "application/json" }); res.end(JSON.stringify(body)); };
    const url = req.url ?? "";
    try {
      if (url.endsWith("/control")) {
        const c = JSON.parse(raw || "{}");
        if (c.subscription || c.seats !== undefined || c.until !== undefined) subscribe(c.subscription ?? "keep", c.seats, c.until);
        if (c.silent !== undefined) silent = !!c.silent;
        if (c.down !== undefined) { down = !!c.down; if (down) for (const p of peers) p.sock.destroy(); }
        return send(200, { plan: t.license_modules[0] ?? null, calls, ops, messages, lines: peers.size, bytesIn, find: c.find ? seen.some((s) => s.includes(c.find)) : undefined, rows: Object.fromEntries(Object.entries(t).filter(([k]) => k.startsWith("online_")).map(([k, v]) => [k, v.length])) });
      }
      if (down) return req.socket.destroy();
      calls++; bytesIn += raw.length; seen.push(raw);
      const b = JSON.parse(raw || "{}");
      ops[b.op ?? url] = (ops[b.op ?? url] ?? 0) + 1;
      if (url.endsWith("/activate-module")) {
        const k = /^TEST-ONLINE(?:-(\d+)-(\d+))?$/.exec(String(b.activationKey ?? ""));
        if (!k) return send(404, { error: "key_invalid", message: "Clé d'activation invalide." });
        const term = renewed(t.license_modules[0] ?? null, { seats: Number(k[1] ?? 3), months: Number(k[2] ?? 12) });
        t.license_modules = [{ license_id: "l1", module_key: "online", enabled: true, ...term }];
        return send(200, { token: null, status: "active", modules: ["payroll"], ...term });
      }
      const r = await handle(db, b);
      send(r.status, r.body);
    } catch (e) { send(500, { error: "server_error", message: String(e) }); }
  });
}).on("upgrade", upgrade).listen(port, "127.0.0.1", () => console.log("online test server on " + port));
