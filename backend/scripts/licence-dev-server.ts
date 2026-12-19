// LOCAL COPY OF THE LICENCE SERVER, for tests only. Never deployed, never talks to the real one.
// The real SQL files (backend/supabase/migrations) in a real PostgreSQL (PGlite, in memory), the real functions
// (activate, validate, activate-module, online) unchanged, the real access rules (row security, is_admin), and as much of
// Supabase's REST, sign-in and open line as the two programs use.
//
//   npm i @electric-sql/pglite @supabase/supabase-js@2.45.4 @noble/ed25519@2.1.0 @noble/hashes@1.4.0   (in any folder)
//   LICENCE_DEV_MODULES=<that folder> LICENCE_DEV_OUT=<folder for the test signing key> node backend/scripts/licence-dev-server.ts 8792
//
// Test admin: admin@exemple.dz / any password (local only). Tests: POST /control {"sql":"…"} runs SQL as the database owner,
// {"down":true} cuts everything.
import http from "node:http";
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { createRequire, registerHooks } from "node:module";
import { pathToFileURL, fileURLToPath } from "node:url";
import { line, peers, upgrade } from "./dev-realtime.ts";

const port = Number(process.argv[2] ?? 8792);
const here = path.dirname(fileURLToPath(import.meta.url)), supa = path.join(here, "..", "supabase");
const functions = process.env.LICENCE_DEV_FUNCTIONS ?? path.join(supa, "functions");
const need = createRequire(path.join(process.env.LICENCE_DEV_MODULES!, "x.js"));
const file = (name: string) => pathToFileURL(need.resolve(name)).href;

// ---- the functions' web imports → the same packages, from the local folder
let handler: (r: Request) => Promise<Response>;
(globalThis as any).__serve = (h: typeof handler) => { handler = h; };
const web: Record<string, string> = {
  "https://deno.land/std@0.224.0/http/server.ts": "data:text/javascript,export const serve = globalThis.__serve;",
  "https://esm.sh/@supabase/supabase-js@2.45.4": "data:text/javascript," + encodeURIComponent(`import m from ${JSON.stringify(file("@supabase/supabase-js"))}; export const createClient = m.createClient;`),
  "https://esm.sh/@noble/ed25519@2.1.0": file("@noble/ed25519"),
  "https://esm.sh/@noble/hashes@1.4.0/sha512": file("@noble/hashes/sha512"),
};
registerHooks({ resolve: (spec, ctx, next) => (web[spec] ? { url: web[spec], shortCircuit: true } : next(spec, ctx)) });

// ---- a signing key of its own: a token signed here is worth nothing to the real program
const out = process.env.LICENCE_DEV_OUT!, keyFile = path.join(out, "test-signing.json");
if (!fs.existsSync(keyFile)) {
  const k = crypto.generateKeyPairSync("ed25519");
  const hex = (o: crypto.KeyObject, f: "d" | "x") => Buffer.from(o.export({ format: "jwk" })[f]!, "base64url").toString("hex");
  fs.writeFileSync(keyFile, JSON.stringify({ private: hex(k.privateKey, "d"), public: hex(k.privateKey, "x") }));
}
const env: Record<string, string> = {
  SUPABASE_URL: `http://127.0.0.1:${port}`, SUPABASE_SERVICE_ROLE_KEY: "service", LICENSE_SIGNING_PRIVATE_KEY: JSON.parse(fs.readFileSync(keyFile, "utf8")).private,
};
(globalThis as any).Deno = { env: { get: (k: string) => env[k] } };

// ---- the database: the real migration files, in order
const { PGlite } = need("@electric-sql/pglite");
const pg = new PGlite();
const ADMIN = "00000000-0000-4000-8000-000000000001", STRANGER = "00000000-0000-4000-8000-000000000002";
await pg.exec(`
  create role anon nologin; create role authenticated nologin; create role service_role nologin bypassrls;
  create schema auth; create table auth.users (id uuid primary key, email text);
  create function auth.uid() returns uuid language sql stable as $$ select nullif(current_setting('request.uid', true), '')::uuid $$;
  grant usage on schema auth to anon, authenticated, service_role;
  insert into auth.users values ('${ADMIN}', 'admin@exemple.dz'), ('${STRANGER}', 'client@exemple.dz');
  alter default privileges in schema public grant all on tables to anon, authenticated, service_role;
  alter default privileges in schema public grant all on sequences to anon, authenticated, service_role;
  alter default privileges in schema public grant execute on functions to anon, authenticated, service_role;
`);
const until = process.env.LICENCE_DEV_UNTIL; // run the files up to this one only (to prove an upgrade of existing data)
// LICENCE_DEV_SQL: a second folder of SQL files (what is installed on the real server but is not in this public repository)
const dirs = [path.join(supa, "migrations"), ...(process.env.LICENCE_DEV_SQL ? [process.env.LICENCE_DEV_SQL] : [])];
const files = dirs.flatMap((d) => fs.readdirSync(d).filter((f) => f.endsWith(".sql")).map((f) => ({ name: f, at: path.join(d, f) }))).sort((a, b) => a.name.localeCompare(b.name));
async function migrate(from: string, to: string) {
  for (const { name: f, at } of files) {
    if (f <= from || (to && f > to)) continue;
    if (f.startsWith("0011")) await pg.exec(`insert into admin_users (user_id) values ('${ADMIN}') on conflict do nothing`);
    await pg.exec(fs.readFileSync(at, "utf8"));
  }
}
await migrate("", until ?? "");

// ---- REST, one transaction per request, with the caller's own rights
const id = (s: string) => { if (!/^[a-z_][a-z0-9_]*$/.test(s)) throw new Error("name " + s); return `"${s}"`; };
const val = (v: unknown) => (v !== null && typeof v === "object" ? JSON.stringify(v) : v);
function where(q: URLSearchParams, args: unknown[]): string {
  const one = (col: string, expr: string): string => {
    const dot = expr.indexOf("."), op = expr.slice(0, dot), v = expr.slice(dot + 1);
    if (op === "not") return "not (" + one(col, v) + ")";
    if (op === "in") { const l = v.slice(1, -1).split(",").map((x) => x.replace(/^"|"$/g, "")); return `${id(col)}::text in (${l.map((x) => "$" + args.push(x)).join(",")})`; }
    if (op === "is") return `${id(col)} is ${v === "null" ? "null" : v === "true" ? "true" : "false"}`;
    const sql = ({ eq: "=", neq: "<>", gt: ">", gte: ">=", lt: "<", lte: "<=", ilike: "ilike", like: "like" } as Record<string, string>)[op];
    if (!sql) throw new Error("operator " + op);
    args.push(/like/.test(op) ? v.replace(/\*/g, "%") : v);
    return /like/.test(op) ? `${id(col)}::text ${sql} $${args.length}` : `${id(col)} ${sql} $${args.length}`;
  };
  const parts: string[] = [];
  for (const [k, v] of q) {
    if (["select", "order", "limit", "offset", "on_conflict", "columns"].includes(k)) continue;
    parts.push(k === "or" ? "(" + v.slice(1, -1).split(/,(?![^(]*\))/).map((x) => one(x.slice(0, x.indexOf(".")), x.slice(x.indexOf(".") + 1))).join(" or ") + ")" : one(k, v));
  }
  return parts.length ? " where " + parts.join(" and ") : "";
}
async function rest(req: http.IncomingMessage, url: URL, raw: string): Promise<{ status: number; body?: unknown; headers?: Record<string, string> }> {
  const token = (req.headers.authorization ?? "").replace("Bearer ", "");
  const [role, uid] = token === "service" ? ["service_role", ""] : token === "admin-token" ? ["authenticated", ADMIN] : token === "client-token" ? ["authenticated", STRANGER] : ["anon", ""];
  const name = url.pathname.slice("/rest/v1/".length), q = url.searchParams, prefer = String(req.headers.prefer ?? ""), body = raw ? JSON.parse(raw) : null;
  try {
    return await pg.transaction(async (tx: any) => {
      await tx.exec(`set local role ${role}; select set_config('request.uid', '${uid}', true);`);
      const args: unknown[] = [];
      if (name.startsWith("rpc/")) {
        const fn = name.slice(4), p = Object.entries(body ?? {});
        const kind = (await tx.query("select proretset, prorettype::regtype::text as t from pg_proc where proname = $1 and pronamespace = 'public'::regnamespace", [fn])).rows[0];
        if (!kind) return { status: 404, body: { message: "Could not find the function public." + fn } };
        const r = await tx.query(`select * from ${id(fn)}(${p.map(([k, v]) => `${id(k)} => $${args.push(val(v))}`).join(", ")})`, args);
        return kind.t === "void" ? { status: 204 } : { status: 200, body: kind.proretset ? r.rows : Object.values(r.rows[0])[0] };
      }
      const cols = (q.get("select") ?? "*").split(",").map((c) => (c === "*" ? "*" : id(c))).join(", ");
      let rows: any[] = [], headers: Record<string, string> = {}, status = 200;
      if (req.method === "GET" || req.method === "HEAD") {
        const w = where(q, args);
        const order = q.get("order") ? " order by " + q.get("order")!.split(",").map((o) => { const [c, d] = o.split("."); return id(c) + (d === "desc" ? " desc" : ""); }).join(", ") : "";
        const m = /^(\d+)-(\d+)$/.exec(String(req.headers.range ?? "")), from = m ? Number(m[1]) : Number(q.get("offset") ?? 0);
        const limit = m ? Number(m[2]) - from + 1 : q.get("limit") ? Number(q.get("limit")) : null;
        if (prefer.includes("count=exact")) {
          const n = (await tx.query(`select count(*)::int n from ${id(name)}${w}`, args)).rows[0].n;
          headers["Content-Range"] = `${from}-${Math.max(from, n - 1)}/${n}`;
        }
        rows = (await tx.query(`select ${cols} from ${id(name)}${w}${order}${limit !== null ? " limit " + limit : ""} offset ${from}`, args)).rows;
      } else if (req.method === "POST") {
        const list: any[] = Array.isArray(body) ? body : [body], keys = Object.keys(list[0]);
        const on = q.get("on_conflict"), merge = prefer.includes("merge-duplicates") && on;
        const set = keys.filter((k) => !on?.split(",").includes(k)).map((k) => `${id(k)} = excluded.${id(k)}`).join(", ");
        rows = (await tx.query(`insert into ${id(name)} (${keys.map(id).join(", ")}) values ${list.map((r) => "(" + keys.map((k) => "$" + args.push(val(r[k]))).join(", ") + ")").join(", ")}${merge ? ` on conflict (${on!.split(",").map(id).join(", ")}) do update set ${set}` : ""} returning ${cols}`, args)).rows;
        status = 201;
      } else if (req.method === "PATCH") {
        const set = Object.entries(body).map(([k, v]) => `${id(k)} = $${args.push(val(v))}`).join(", ");
        rows = (await tx.query(`update ${id(name)} set ${set}${where(q, args)} returning ${cols}`, args)).rows;
      } else rows = (await tx.query(`delete from ${id(name)}${where(q, args)} returning ${cols}`, args)).rows;
      if (req.method !== "GET" && !prefer.includes("return=representation")) return { status: req.method === "POST" ? 201 : 204, headers };
      if (String(req.headers.accept).includes("pgrst.object")) {
        if (rows.length !== 1) return { status: 406, body: { code: "PGRST116", details: `The result contains ${rows.length} rows`, message: "JSON object requested, multiple (or no) rows returned" } };
        return { status, body: rows[0], headers };
      }
      return { status, body: rows, headers };
    });
  } catch (e: any) {
    const status = e.code === "42501" ? 403 : /^P0|^23/.test(e.code ?? "") ? 400 : 500;
    return { status, body: { code: e.code, message: e.message } };
  }
}

const fn: Record<string, typeof handler> = {};
for (const f of ["activate", "validate", "activate-module", "online"]) { await import(pathToFileURL(path.join(functions, f, "index.ts")).href); fn[f] = handler!; }

const server = http.createServer((req, res) => {
  let raw = "";
  req.setEncoding("utf8");
  req.on("data", (c) => (raw += c));
  req.on("end", async () => {
    const url = new URL(req.url!, env.SUPABASE_URL);
    const send = (status: number, body?: unknown, headers: Record<string, string> = {}) => {
      res.writeHead(status, { "Content-Type": "application/json", ...headers }); res.end(body === undefined ? "" : JSON.stringify(body));
    };
    try {
      if (url.pathname === "/control") {
        const c = JSON.parse(raw || "{}");
        if (c.down !== undefined) { line.down = !!c.down; if (line.down) for (const p of peers) p.sock.destroy(); }
        if (c.migrate) await migrate(until ?? "", "");
        return send(200, c.sql ? (await pg.exec(c.sql)).map((r: any) => r.rows) : { ok: true, lines: peers.size });
      }
      if (line.down) return req.socket.destroy();
      if (url.pathname.startsWith("/auth/v1/token")) {
        const b = JSON.parse(raw), who = b.email === "client@exemple.dz" || b.refresh_token === "client-refresh" ? "client" : "admin";
        return send(200, { access_token: who + "-token", refresh_token: who + "-refresh", expires_in: 3600, user: { email: who + "@exemple.dz" } });
      }
      if (url.pathname.startsWith("/rest/v1/")) { const r = await rest(req, url, raw); return send(r.status, r.body, r.headers); }
      const f = fn[url.pathname.replace("/functions/v1/", "")];
      if (!f) return send(404, { message: "not here: " + url.pathname });
      const r = await f(new Request(url, { method: req.method, headers: { "Content-Type": "application/json" }, body: raw || undefined }));
      send(r.status, JSON.parse(await r.text()));
    } catch (e: any) { send(500, { error: "server_error", message: String(e?.message ?? e) }); }
  });
});
server.on("upgrade", upgrade).listen(port, "127.0.0.1", () => console.log("local licence server on " + port + " (" + files.length + " SQL files)"));
