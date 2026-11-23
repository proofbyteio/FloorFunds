// Address dropdown options for Create location and Create client.
// DEC-258/260: countries, regions, postal rules, and time zones come from GET /api/lookups/*.

export const DEFAULT_COUNTRY = "US";

/** @deprecated Prefer loadCountries(); kept empty so accidental sync use fails closed. */
export const COUNTRIES = [];
/** @deprecated Prefer loadRegions(country). */
export const US_STATES = [];
/** @deprecated Prefer loadRegions(country). */
export const CA_PROVINCES = [];
/** @deprecated Prefer loadTimeZones(country). */
export const TIME_ZONES = [];

/** Field length limits for create/edit (UI maxlength). Postal max comes from the postal-rule API when available. */
export const FIELD_LIMITS = {
  name: 100,
  address_line_1: 100,
  address_line_2: 40,
  city: 50,
  postal_code_us: 10,
  postal_code_ca: 7,
  // Typing buffer for punctuation; stored E.164 is ≤ 16 including '+'.
  phone: 32,
  // Editable calling-code box (DEC-367); stored phone remains one E.164 string.
  phone_cc: 5,
  email: 100,
};

/** On-screen phone hint (DEC-359 two-box UI): country code + national; server decides validity. */
export const PHONE_HINT = "Country code and 10-digit number, like +1 and 415 555 0198.";

/**
 * Split a stored phone (E.164 or national) into country-code and national boxes.
 * DEC-359 / DEC-369: UI-only; API still stores one string.
 * @param {string} stored
 * @returns {{ cc: string, national: string }}
 */
export function splitPhoneParts(stored) {
  const raw = String(stored ?? "").trim();
  if (!raw) return { cc: "+1", national: "" };
  const digits = raw.replace(/\D/g, "");
  if (raw.startsWith("+")) {
    if (digits.startsWith("1")) {
      return { cc: "+1", national: digits.slice(1) };
    }
    // Non-+1 E.164: keep a short leading code and the trailing national digits.
    const ccLen = Math.max(1, Math.min(3, digits.length - 10));
    return { cc: `+${digits.slice(0, ccLen)}`, national: digits.slice(ccLen) };
  }
  if (digits.length === 11 && digits.startsWith("1")) {
    return { cc: "+1", national: digits.slice(1) };
  }
  if (digits.length === 10) {
    return { cc: "+1", national: digits };
  }
  return { cc: "+1", national: raw };
}

/**
 * Join country-code + national boxes into one phone string for the API (E.164-shaped).
 * DEC-369: no server/DB change; the API still receives a single `phone` value.
 * @param {string} cc
 * @param {string} national
 */
export function joinPhoneParts(cc, national) {
  const natRaw = String(national ?? "").trim();
  if (!natRaw) return "";
  if (natRaw.startsWith("+")) return natRaw.replace(/\s+/g, "");
  let ccNorm = String(cc ?? "").trim() || "+1";
  ccNorm = ccNorm.replace(/\s+/g, "");
  if (!ccNorm.startsWith("+")) ccNorm = `+${ccNorm.replace(/^\++/, "")}`;
  let natDigits = "";
  for (const ch of natRaw) {
    if (/\s/.test(ch) || ch === "-" || ch === "." || ch === "(" || ch === ")") continue;
    natDigits += ch;
  }
  if (!natDigits) return "";
  if (ccNorm === "+1" && natDigits.length === 11 && natDigits.startsWith("1")) {
    natDigits = natDigits.slice(1);
  }
  return `${ccNorm}${natDigits}`;
}

/**
 * Fill the two phone boxes from a stored value (load / edit / Copy from client).
 * @param {HTMLInputElement | null | undefined} phoneCcEl
 * @param {HTMLInputElement | null | undefined} phoneEl
 * @param {string} stored
 */
export function fillPhoneFields(phoneCcEl, phoneEl, stored) {
  const parts = splitPhoneParts(stored);
  if (phoneCcEl) phoneCcEl.value = parts.cc;
  if (phoneEl) phoneEl.value = parts.national;
}

/**
 * Paste normalize modes matching OrgFormValidation server rules (DEC-392):
 * - collapse: Normalize() — trim + collapse whitespace + NFC (name, street, city)
 * - trim: Email() — trim only; do not collapse internal spaces
 * - phone: PhoneNumber() — strip whitespace and - . ( )
 * - postal: PostalAsync us_zip/ca_postal — trim then strip all whitespace
 * @param {string} clip
 * @param {"collapse"|"trim"|"phone"|"postal"} mode
 */
export function normalizePasteClip(clip, mode = "collapse") {
  const raw = String(clip ?? "");
  if (mode === "trim") return raw.trim();
  if (mode === "phone") {
    let out = "";
    for (const ch of raw) {
      if (/\s/.test(ch) || ch === "-" || ch === "." || ch === "(" || ch === ")") continue;
      out += ch;
    }
    return out;
  }
  if (mode === "postal") return raw.trim().replace(/\s+/g, "");
  // collapse === OrgFormValidation.Normalize
  let t = raw.trim();
  if (t.length === 0) return "";
  try { t = t.normalize("NFC"); } catch { /* ignore */ }
  return t.replace(/\s+/g, " ");
}

/**
 * SSE2 L4 / DEC-392: on paste, normalize exactly as the server does for that field
 * before maxlength truncates. Do not collapse internal spaces unless the server stores
 * the value collapsed.
 * @param {HTMLInputElement | HTMLTextAreaElement | null | undefined} el
 * @param {"collapse"|"trim"|"phone"|"postal"} [mode]
 */
export function bindTrimBeforeMaxlength(el, mode = "collapse") {
  // Tests may pass plain objects without dataset / addEventListener.
  if (!el || !el.dataset || typeof el.addEventListener !== "function") return;
  if (el.dataset.trimMaxBound === "1") return;
  el.dataset.trimMaxBound = "1";
  el.addEventListener("paste", (e) => {
    const max = el.maxLength;
    if (!Number.isFinite(max) || max < 0) return;
    const clip = e.clipboardData?.getData("text");
    if (clip == null) return;
    e.preventDefault();
    const normalized = normalizePasteClip(clip, mode);
    const start = el.selectionStart ?? el.value.length;
    const end = el.selectionEnd ?? el.value.length;
    const next = `${el.value.slice(0, start)}${normalized}${el.value.slice(end)}`.slice(0, max);
    el.value = next;
    const caret = Math.min(start + normalized.length, next.length);
    try { el.setSelectionRange(caret, caret); } catch { /* ignore */ }
    el.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

/**
 * UX-R7: API lookup labels append " (CODE)". Pack shows names without codes.
 * @param {string} label
 * @param {string} [codeOrValue]
 */
export function lookupDisplayLabel(label, codeOrValue) {
  const raw = String(label ?? "").trim();
  if (!raw) return codeOrValue ? String(codeOrValue) : "";
  const stripped = raw.replace(/\s*\([^)]+\)\s*$/, "").trim();
  return stripped || raw;
}

/**
 * @param {(path: string) => Promise<{status:number, body?: any}>} apiGet
 */
export async function loadCountries(apiGet) {
  const res = await apiGet("/api/lookups/countries");
  if (res.status !== 200 || !Array.isArray(res.body?.countries)) return [];
  return res.body.countries.map((c) => ({
    code: c.code,
    label: lookupDisplayLabel(c.label, c.code),
  }));
}

/**
 * @param {(path: string) => Promise<{status:number, body?: any}>} apiGet
 * @param {string} country
 */
export async function loadRegions(apiGet, country) {
  if (!country) return [];
  const res = await apiGet("/api/lookups/regions?country=" + encodeURIComponent(country));
  if (res.status !== 200 || !Array.isArray(res.body?.regions)) return [];
  return res.body.regions.map((r) => ({
    code: r.code,
    label: lookupDisplayLabel(r.label, r.code),
  }));
}

/**
 * @param {(path: string) => Promise<{status:number, body?: any}>} apiGet
 * @param {string} country
 */
export async function loadTimeZones(apiGet, country) {
  if (!country) return [];
  const res = await apiGet("/api/lookups/time-zones?country=" + encodeURIComponent(country));
  if (res.status !== 200 || !Array.isArray(res.body?.time_zones)) return [];
  return res.body.time_zones.map((z) => ({
    value: z.value,
    label: lookupDisplayLabel(z.label, z.value),
  }));
}

/**
 * @param {(path: string) => Promise<{status:number, body?: any}>} apiGet
 * @param {string} country
 */
export async function loadPostalRule(apiGet, country) {
  if (!country) return null;
  const res = await apiGet("/api/lookups/postal-rule?country=" + encodeURIComponent(country));
  if (res.status !== 200 || !res.body) return null;
  return {
    pattern: res.body.pattern,
    max_length: res.body.max_length,
    normalize: res.body.normalize,
  };
}

export function regionsFor(country) {
  return [];
}

export function postalMaxLength(country, rule) {
  if (rule && Number.isInteger(rule.max_length)) return rule.max_length;
  if (country === "CA") return FIELD_LIMITS.postal_code_ca;
  return FIELD_LIMITS.postal_code_us;
}

/** CA: strip spaces + uppercase; format A1A1A1 → A1A 1A1 only when exactly 6 chars (F1: never truncate). */
export function normalizePostal(country, value, rule) {
  let v = String(value ?? "").trim();
  const mode = rule?.normalize || (country === "CA" ? "ca_postal" : country === "US" ? "us_zip" : "none");
  if (mode === "ca_postal") {
    v = v.toUpperCase().replace(/\s+/g, "");
    if (v.length !== 6) return v; // leave untruncated; postalError / server reject
    return v.slice(0, 3) + " " + v.slice(3);
  }
  if (mode === "us_zip") return v.replace(/\s+/g, "");
  return v;
}
