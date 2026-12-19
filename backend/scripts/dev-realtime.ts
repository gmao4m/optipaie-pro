// Supabase's open connection (Realtime, protocol 1.0.0) for the two local test servers. Never deployed.
import http from "node:http";
import crypto from "node:crypto";
import type { Duplex } from "node:stream";

type Row = Record<string, any>;
/** What the tests may look at or change: cut the lines, close without a word, every message seen. */
export const line = { down: false, silent: false, messages: 0, seen: [] as string[] };

// As far as the program uses it: channels, presence, broadcast.
export const peers = new Set<{ sock: Duplex; topics: Map<string, { key: string; ref: string | null }>; send: (topic: string, event: string, payload: unknown, ref?: string | null) => void }>();
export function upgrade(req: http.IncomingMessage, sock: Duplex) {
  if (line.down) return sock.destroy();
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
  sock.on("close", () => { if (!line.silent) for (const t of [...me.topics.keys()]) leave(t); peers.delete(me); });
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
        line.seen.push(JSON.stringify(m)); line.messages++;
        for (const p of on(m.topic)) if (p !== me) { line.messages++; p.send(m.topic, "broadcast", m.payload); }
      } else me.send(m.topic, "phx_reply", { status: "ok", response: {} }, m.ref);
    }
  });
}
