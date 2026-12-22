// POST /online — the online feature (1.54.0). See core.ts: all the logic is there and is tested locally.
// Deploy:  supabase functions deploy online --no-verify-jwt
import { serve } from "https://deno.land/std@0.224.0/http/server.ts";
import { json, preflight } from "../_shared/cors.ts";
import { serviceClient } from "../_shared/supabase.ts";
import { handle, type Row, type Store } from "./core.ts";

function store(): Store {
  const db = serviceClient();
  const check = (error: { message: string } | null) => { if (error) throw new Error(error.message); };
  return {
    async one(table, match) {
      const { data, error } = await db.from(table).select("*").match(match).limit(1);
      check(error);
      return (data?.[0] as Row) ?? null;
    },
    async list(table, match, opts) {
      let q = db.from(table).select("*").match(match);
      if (opts?.after !== undefined) q = q.gt("id", opts.after);
      if (table === "online_messages" || table === "online_changes") q = q.order("id");
      if (opts?.limit) q = q.limit(opts.limit);
      const { data, error } = await q;
      check(error);
      return (data as Row[]) ?? [];
    },
    async insert(table, row) {
      const { data, error } = await db.from(table).insert(row).select("*").single();
      check(error);
      return data as Row;
    },
    async update(table, match, patch) {
      const { data, error } = await db.from(table).update(patch).match(match).select("id");
      check(error);
      return data?.length ?? 0;
    },
    async rpc(name, args) {
      const { data, error } = await db.rpc(name, args);
      check(error);
      return data;
    },
    async remove(table, match, below) {
      let q = db.from(table).delete().match(match);
      if (below) q = q.lt(below.column, below.value);
      const { error } = await q;
      check(error);
    },
  };
}

serve(async (req) => {
  if (req.method === "OPTIONS") return preflight();
  if (req.method !== "POST") return json({ error: "method_not_allowed" }, 405);
  let body: Row;
  let size = 0;
  try {
    const raw = await req.text();
    size = raw.length;
    body = JSON.parse(raw);
  } catch {
    return json({ error: "invalid_request" }, 400);
  }
  // 1.61.0: one count per call, for the admin console's « coût du mois » (private table online_usage). Never blocks.
  try { await serviceClient().rpc("online_count", { p_bytes: size }); } catch (_e) { /* counting never breaks the request */ }
  try {
    const r = await handle(store(), body);
    return json(r.body, r.status);
  } catch (e) {
    console.error("online:", String(e)); // never the body: it is the customer's encrypted data
    return json({ error: "server_error" }, 500);
  }
});
