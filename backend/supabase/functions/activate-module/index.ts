// POST /activate-module
//   Body: { productKey, licenseKey, deviceId, activationKey, appVersion? }
//   Redeems a SINGLE-USE module activation key: validates it, enables the module
//   on the license, marks the key used (atomically — replay/reuse safe), and
//   returns a fresh Ed25519-signed token that now includes the module.
//
//   Responses:
//     200 { token, status:'active', modules:[...] }
//     400 invalid_request | unknown_product
//     403 wrong_product | key_wrong_license | key_revoked | key_expired
//         | module_already_active | device_mismatch
//     404 key_invalid
//     409 key_used
//
//   1.55.0: a key for the « online » subscription carries a number of users and a number of months
//   (activation_keys.seats / .months). Entering one ADDS its months to the running subscription (or starts today once
//   it ended) and sets the number of users: a renewal entered early is accepted, nothing is lost, nobody joins again.
//
//   1.66.0: an ON-DEMAND online key (ONLINE-…, activation_keys.on_demand) belongs to nobody until it is typed here. The
//   whole step is one database function, redeem_online_key (migration 0017): every key keeps its own places and its own date.
//   The answer also says seats (now) + expires_at (the first end to come) + ending (how many places end that day). Spaces, dashes and lower case do not matter, for every key.
import { serve } from "https://deno.land/std@0.224.0/http/server.ts";
import { json, preflight } from "../_shared/cors.ts";
import { serviceClient } from "../_shared/supabase.ts";
import {
  audit,
  buildSignedToken,
  getCustomerName,
  getProductByKey,
  logActivation,
  resolveModules,
} from "../_shared/license.ts";
import { renewed } from "../_shared/plan.ts";
import { canonicalKey, isLicenceKey } from "../_shared/keys.ts";

serve(async (req) => {
  if (req.method === "OPTIONS") return preflight();
  if (req.method !== "POST") return json({ error: "method_not_allowed" }, 405);

  let body: {
    productKey?: string;
    licenseKey?: string;
    deviceId?: string;
    activationKey?: string;
    appVersion?: string;
  };
  try {
    body = await req.json();
  } catch {
    return json({ error: "invalid_request", message: "Body must be JSON." }, 400);
  }

  const productKey = (body.productKey ?? "").trim();
  const licenseKey = (body.licenseKey ?? "").trim().toUpperCase();
  const deviceId = (body.deviceId ?? "").trim();
  const activationKey = canonicalKey(body.activationKey ?? "");
  const appVersion = (body.appVersion ?? "").trim();

  if (!productKey || !licenseKey || !deviceId || !activationKey) {
    return json(
      { error: "invalid_request", message: "productKey, licenseKey, deviceId and activationKey are required." },
      400,
    );
  }

  const db = serviceClient();
  const nowIso = new Date().toISOString();

  let product;
  try {
    product = await getProductByKey(db, productKey);
  } catch (e) {
    console.error(String(e));
    return json({ error: "server_error", message: "Erreur serveur. Réessayez plus tard." }, 500);
  }
  if (!product) {
    console.warn(`unknown_product: productKey=${JSON.stringify(productKey)}`);
    return json({ error: "unknown_product", message: "Produit inconnu." }, 400);
  }

  const fail = async (status: number, code: string, message: string, licenseId?: string | null) => {
    await logActivation(db, { license_id: licenseId ?? null, device_id: deviceId, action: "module_activate", result: code, app_version: appVersion });
    await audit(db, {
      action: "module.validation_failed",
      product_id: product.id,
      product_key: product.key,
      license_id: licenseId ?? null,
      details: { reason: code, activationKey, deviceId },
    });
    return json({ error: code, message }, status);
  };

  const redeemOnDemand = async () => {
    const { data: lic, error: licError } = await db.from("licenses").select("*").eq("license_key", licenseKey).maybeSingle();
    if (licError) return json({ error: "server_error", message: "Erreur serveur. Réessayez plus tard." }, 500);
    if (!lic || lic.product_id !== product.id) return await fail(403, "license_inactive", "Activez d'abord votre licence.");
    const { data: device } = await db
      .from("devices").select("id").eq("license_id", lic.id).eq("device_id", deviceId).eq("is_active", true).maybeSingle();
    if (!device) return await fail(409, "device_mismatch", "Licence non activée sur cet appareil.", lic.id);

    const { data, error } = await db.rpc("redeem_online_key", { p_key_code: activationKey, p_license_id: lic.id, p_device: deviceId });
    const r = data?.[0];
    if (error || !r) {
      console.error("redeem_online_key:", error?.message); // nothing was written: the key is still good
      return json({ error: "server_error", message: "Erreur serveur. Réessayez plus tard." }, 500);
    }
    if (r.result !== "ok") {
      const said: Record<string, [number, string]> = {
        key_used: [409, "Clé d'activation déjà utilisée."],
        key_revoked: [403, "Clé d'activation annulée."],
        license_inactive: [403, "Activez d'abord votre licence."],
        online_suspended: [403, "Abonnement en ligne suspendu. Contactez votre fournisseur."],
      };
      const [status, message] = said[r.result] ?? [404, "Clé d'activation invalide."];
      return await fail(status, r.result, message, lic.id);
    }

    const term = { expires_at: r.until, seats: r.seats, ending: r.ending };
    const modules = await resolveModules(db, product.id, lic.id, lic.status);
    const { token } = buildSignedToken(lic, product, modules, deviceId, await getCustomerName(db, lic.customer_id));
    await logActivation(db, { license_id: lic.id, device_id: deviceId, action: "module_activate", result: "ok", app_version: appVersion });
    await audit(db, {
      action: "module.activate", product_id: product.id, product_key: product.key,
      license_id: lic.id, license_key: lic.license_key, company_name: lic.company_name,
      details: { module: "online", key_code: activationKey, key_seats: r.key_seats, key_months: r.key_months, deviceId, ...term },
    });
    return json({ token, status: lic.status, modules, ...term }, 200);
  };

  // 1. The key must exist.
  const { data: key, error: keyError } = await db
    .from("activation_keys")
    .select("*")
    .eq("key_code", activationKey)
    .maybeSingle();
  if (keyError) return json({ error: "server_error", message: "Erreur serveur. Réessayez plus tard." }, 500);
  if (!key) {
    return await fail(404, "key_invalid", isLicenceKey(activationKey)
      ? "Ceci est une clé de licence, pas une clé en ligne."
      : "Clé d'activation invalide.");
  }

  // 1b. A key made on demand: for whichever active licence types it first. Nothing is ever said about who used it.
  if (key.on_demand) return await redeemOnDemand();

  // 2. The key's license must exist, match the caller's license and product.
  const { data: lic } = await db.from("licenses").select("*").eq("id", key.license_id).maybeSingle();
  if (!lic) return await fail(404, "key_invalid", "Licence introuvable.", key.license_id);
  if (lic.product_id !== product.id) {
    return await fail(403, "wrong_product", "Cette clé n'appartient pas à ce logiciel.", lic.id);
  }
  if (lic.license_key.toUpperCase() !== licenseKey) {
    return await fail(403, "key_wrong_license", "Cette clé n'appartient pas à votre licence.", lic.id);
  }

  // 3. The device must be one this license was activated on.
  const { data: device } = await db
    .from("devices").select("id").eq("license_id", lic.id).eq("device_id", deviceId).eq("is_active", true).maybeSingle();
  if (!device) return await fail(409, "device_mismatch", "Licence non activée sur cet appareil.", lic.id);

  // 4. Key status checks (precise errors before the atomic claim).
  if (key.status === "revoked") return await fail(403, "key_revoked", "Clé d'activation révoquée.", lic.id);
  if (key.status === "used") return await fail(409, "key_used", "Clé d'activation déjà utilisée.", lic.id);
  if (key.expires_at && new Date(key.expires_at).getTime() < Date.now()) {
    await db.from("activation_keys").update({ status: "expired" }).eq("id", key.id).eq("status", "unused");
    return await fail(403, "key_expired", "Clé d'activation expirée.", lic.id);
  }

  // 5. Already active? Do NOT consume the key.
  const { data: existing } = await db
    .from("license_modules").select("*").eq("license_id", lic.id).eq("module_key", key.module_key).maybeSingle();
  // An ended subscription is renewed with a new key: only a module still running is "already active".
  // A plan key (users + months) is always accepted: it extends.
  const plan = key.months != null && key.seats != null;
  const ended = !!existing?.expires_at && new Date(existing.expires_at).getTime() < Date.now();
  if (!plan && existing && existing.enabled && !ended) {
    return await fail(403, "module_already_active", "Ce module est déjà activé.", lic.id);
  }

  // 6. ATOMIC single-use claim — only succeeds if still 'unused' (blocks replay/race).
  const { data: claimed } = await db
    .from("activation_keys")
    .update({ status: "used", used_at: nowIso, used_device: deviceId })
    .eq("id", key.id)
    .eq("status", "unused")
    .select("id")
    .maybeSingle();
  if (!claimed) return await fail(409, "key_used", "Clé d'activation déjà utilisée.", lic.id);

  // 7. Enable the module (carry the key's optional expiry; a plan key extends and sets the number of users).
  const term = plan ? renewed(existing, key) : { expires_at: key.expires_at };
  await db.from("license_modules").upsert(
    {
      license_id: lic.id,
      product_id: product.id,
      module_key: key.module_key,
      enabled: true,
      ...term,
      activated_at: nowIso,
    },
    { onConflict: "license_id,module_key" },
  );

  // 8. Fresh signed token with the new module.
  const customerName = await getCustomerName(db, lic.customer_id);
  const modules = await resolveModules(db, product.id, lic.id, lic.status);
  const { token } = buildSignedToken(lic, product, modules, deviceId, customerName);

  await logActivation(db, { license_id: lic.id, device_id: deviceId, action: "module_activate", result: "ok", app_version: appVersion });
  await audit(db, {
    action: "module.activate",
    product_id: product.id,
    product_key: product.key,
    license_id: lic.id,
    license_key: lic.license_key,
    company_name: lic.company_name,
    details: { module: key.module_key, key_code: activationKey, deviceId, ...term },
  });

  return json({ token, status: lic.status, modules, ...term }, 200);
});
