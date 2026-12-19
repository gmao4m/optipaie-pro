// The keys a customer may type in the « online » box (1.66.0). Pure, no import.
//   ONLINE-XXXXX-XXXXX-XXXXX   made on demand, for nobody in particular
//   MOD-PAY-XXXX-XXXX-XXXX     made for one licence (1.55.0)
//   PAY-XXXX-XXXX-XXXX         his LICENCE key: not for this box

/** The key as it is written in the table, whatever spaces, dashes or lower case he typed. Unknown shapes: trimmed, upper case. */
export function canonicalKey(typed: string): string {
  const raw = (typed ?? "").toUpperCase(), s = raw.replace(/[^0-9A-Z]/g, "");
  let m = /^ONLINE([0-9A-Z]{5})([0-9A-Z]{5})([0-9A-Z]{5})$/.exec(s);
  if (m) return `ONLINE-${m[1]}-${m[2]}-${m[3]}`;
  m = /^(MOD)?([A-Z]{3})([0-9A-Z]{4})([0-9A-Z]{4})([0-9A-Z]{4})$/.exec(s);
  if (m) return `${m[1] ? "MOD-" : ""}${m[2]}-${m[3]}-${m[4]}-${m[5]}`;
  return raw.trim();
}

/** A licence key (PAY-…) typed in the online box by mistake. */
export const isLicenceKey = (canonical: string): boolean => /^PAY(-[0-9A-Z]{4}){3}$/.test(canonical);
