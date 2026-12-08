// POST /device-report — one fingerprint-device report, sent ONLY when the customer pressed « Envoyer » (1.58.0).
// Deploy:  supabase functions deploy device-report --no-verify-jwt
// The body never contains employee data (the desktop masks it); this function still refuses anything oversized,
// keeps at most 30 reports per device per day, and never logs the body.
import { serve } from "https://deno.land/std@0.224.0/http/server.ts";
import { json, preflight } from "../_shared/cors.ts";
import { serviceClient } from "../_shared/supabase.ts";

const MaxBytes = 64 * 1024;
const PerDevicePerDay = 30;

const text = (v: unknown, max: number): string | null =>
  typeof v === "string" && v.length > 0 ? v.slice(0, max) : null;

serve(async (req) => {
  if (req.method === "OPTIONS") return preflight();
  if (req.method !== "POST") return json({ error: "method_not_allowed" }, 405);
  const raw = await req.text();
  if (raw.length > MaxBytes + 4096) return json({ error: "too_large" }, 413);
  let b: Record<string, unknown>;
  try {
    b = JSON.parse(raw);
  } catch {
    return json({ error: "invalid_request" }, 400);
  }
  const reportId = text(b.id, 64);
  if (!reportId || !/^[A-Za-z0-9-]{8,64}$/.test(reportId) || typeof b.report !== "object" || b.report === null) {
    return json({ error: "invalid_request" }, 400);
  }
  try {
    const db = serviceClient();
    const deviceId = text(b.deviceId, 128);
    if (deviceId) {
      const since = new Date(Date.now() - 24 * 3600 * 1000).toISOString();
      const { count } = await db.from("device_reports").select("id", { count: "exact", head: true })
        .eq("device_id", deviceId).gte("received_at", since);
      if ((count ?? 0) >= PerDevicePerDay) return json({ error: "rate_limited" }, 429);
    }
    let licenseId: string | null = null;
    const key = text(b.licenseKey, 64);
    if (key) {
      const { data } = await db.from("licenses").select("id").eq("license_key", key).limit(1);
      licenseId = (data?.[0]?.id as string) ?? null;
    }
    const { error } = await db.from("device_reports").upsert({
      report_id: reportId,
      license_id: licenseId,
      device_id: deviceId,
      app_version: text(b.appVersion, 32),
      kind: text(b.kind, 32),
      worked: b.worked === true,
      outcome: text(b.outcome, 64),
      model: text(b.model, 64),
      variant: text(b.variant, 64),
      report: b.report,
    }, { onConflict: "report_id", ignoreDuplicates: true });
    if (error) throw new Error(error.message);
    return json({ ok: true });
  } catch (e) {
    console.error("device-report:", String(e)); // never the body
    return json({ error: "server_error" }, 500);
  }
});
