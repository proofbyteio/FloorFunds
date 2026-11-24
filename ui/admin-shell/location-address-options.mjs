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
 * ITU-T E.164 calling codes, longest first (DEC-392). Static table — no new npm dep
 * (libphonenumber-js is not a dependency). +1684 (NANP) matches code "1".
 */
export const ITU_CALLING_CODES = Object.freeze([
  "211", "212", "213", "216", "218", "220", "221", "222", "223", "224", "225", "226", "227", "228", "229", "230", "231", "232", "233", "234", "235", "236", "237", "238", "239", "240", "241", "242", "243", "244", "245", "246", "248", "249", "250", "251", "252", "253", "254", "255", "256", "257", "258", "260", "261", "262", "263", "264", "265", "266", "267", "268", "269", "290", "291", "297", "298", "299", "350", "351", "352", "353", "354", "355", "356", "357", "358", "359", "370", "371", "372", "373", "374", "375", "376", "377", "378", "380", "381", "382", "383", "385", "386", "387", "389", "420", "421", "423", "500", "501", "502", "503", "504", "505", "506", "507", "508", "509", "590", "591", "592", "593", "594", "595", "596", "597", "598", "599", "670", "672", "673", "674", "675", "676", "677", "678", "679", "680", "681", "682", "683", "685", "686", "687", "688", "689", "690", "691", "692", "850", "852", "853", "855", "856", "880", "886", "960", "961", "962", "963", "964", "965", "966", "967", "968", "970", "971", "972", "973", "974", "975", "976", "977", "992", "993", "994", "995", "996", "998", "20", "27", "30", "31", "32", "33", "34", "36", "39", "40", "41", "43", "44", "45", "46", "47", "48", "49", "51", "52", "53", "54", "55", "56", "57", "58", "60", "61", "62", "63", "64", "65", "66", "81", "82", "84", "86", "90", "91", "92", "93", "94", "95", "98", "1", "7",
]);

/** Longest-prefix match of digits against ITU_CALLING_CODES. */
export function matchCallingCode(digits) {
  const d = String(digits ?? "");
  for (const code of ITU_CALLING_CODES) {
    if (d.startsWith(code)) return code;
  }
  return null;
}

/**
 * Split a stored phone (E.164 or national) into country-code and national boxes.
 * DEC-359 / DEC-369 / DEC-392: UI-only; API still stores one string. Non-+1 E.164 uses
 * ITU longest-prefix (static table; no new npm dependency).
 * @param {string} stored
 * @returns {{ cc: string, national: string }}
 */
export function splitPhoneParts(stored) {
  const raw = String(stored ?? "").trim();
  if (!raw) return { cc: "+1", national: "" };
  const digits = raw.replace(/\D/g, "");
  if (raw.startsWith("+") && digits) {
    const code = matchCallingCode(digits);
    if (code) return { cc: `+${code}`, national: digits.slice(code.length) };
    // Unknown code: fall back to 1–3 digit prefix leaving room for a national number.
    const ccLen = Math.max(1, Math.min(3, digits.length - 4));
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
/** True when the calling-code box is +1 (US/CA). Never rewrite other codes. */
export function isAcceptedCallingCode(cc) {
  let ccNorm = String(cc ?? "").trim().replace(/\s+/g, "") || "+1";
  if (!ccNorm.startsWith("+")) ccNorm = `+${ccNorm.replace(/^\++/, "")}`;
  return ccNorm === "+1";
}

export function joinPhoneParts(cc, national) {
  const natRaw = String(national ?? "").trim();
  if (!natRaw) return "";
  // r4b-B3 / B5: never let a national that starts with "+" bypass the country-code box;
  // never silently rewrite a non-+1 code to +1.
  let ccNorm = String(cc ?? "").trim() || "+1";
  ccNorm = ccNorm.replace(/\s+/g, "");
  if (!ccNorm.startsWith("+")) ccNorm = `+${ccNorm.replace(/^\++/, "")}`;
  let natDigits = "";
  for (const ch of natRaw) {
    if (/\s/.test(ch) || ch === "-" || ch === "." || ch === "(" || ch === ")" || ch === "+") continue;
    natDigits += ch;
  }
  if (!natDigits) return "";
  if (ccNorm === "+1" && natDigits.length === 11 && natDigits.startsWith("1")) {
    natDigits = natDigits.slice(1);
  }
  return `${ccNorm}${natDigits}`;
}

/**
 * If national starts with +, move a complete E.164 into the code + national boxes.
 * UX F2 / PO L1: do not mis-split incomplete typed prefixes ("+4…"); wait for an
 * ITU match. Pass { force: true } on submit (SA N1 / SSE2 L1).
 * @param {HTMLInputElement | null | undefined} phoneCcEl
 * @param {HTMLInputElement | null | undefined} phoneEl
 * @param {{ force?: boolean }} [opts]
 */
export function absorbLeadingPlusFromNational(phoneCcEl, phoneEl, opts = {}) {
  if (!phoneEl) return;
  const raw = String(phoneEl.value ?? "").trim();
  if (!raw.startsWith("+")) return;
  const digits = raw.replace(/\D/g, "");
  if (!digits) return;
  const code = matchCallingCode(digits);
  if (!opts.force && !code) return;
  const parts = splitPhoneParts(raw);
  if (phoneCcEl) phoneCcEl.value = parts.cc;
  phoneEl.value = parts.national;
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

/** DEC-477 / DEC-429: final at-limit copy. {N} = that field's scalar limit. Straight apostrophe (U+0027). */
export function atLimitCopy(n) {
  return `You've reached the ${n}-character limit.`;
}

/**
 * @param {HTMLInputElement | HTMLTextAreaElement} el
 * @returns {HTMLElement | null}
 */
function ensureLimitStatus(el) {
  if (typeof document === "undefined" || !el || typeof el.insertAdjacentElement !== "function") return null;
  const key = el.id || el.name || "field";
  const statusId = `${key}-limit-status`;
  let status = typeof document.getElementById === "function" ? document.getElementById(statusId) : null;
  if (!status) {
    status = document.createElement("p");
    status.id = statusId;
    status.className = "hint field__limit";
    status.setAttribute("role", "status");
    status.setAttribute("aria-live", "polite");
    status.hidden = true;
    status.dataset.testid = "field-limit-status";
    const host = el.closest?.(".phone") || el;
    try { host.insertAdjacentElement("afterend", status); } catch { return null; }
  }
  if (el.getAttribute && el.id) {
    const d = (el.getAttribute("aria-describedby") || "").split(/\s+/).filter(Boolean);
    if (!d.includes(statusId)) el.setAttribute("aria-describedby", [...d, statusId].join(" "));
  }
  return status;
}

/**
 * @param {HTMLInputElement | HTMLTextAreaElement} el
 * @param {number} max
 */
function syncLimitStatus(el, max) {
  const status = ensureLimitStatus(el);
  if (!status) return;
  const at = Number.isFinite(max) && max > 0 && [...String(el.value ?? "")].length >= max;
  if (at) {
    const copy = atLimitCopy(max);
    if (status.textContent !== copy) status.textContent = copy;
    status.hidden = false;
  } else {
    if (status.textContent) status.textContent = "";
    status.hidden = true;
  }
}

/**
 * DEC-430 / SA R1: set the Unicode-scalar budget and keep HTML maxLength at 2×.
 * Call this whenever a dynamic limit changes (postal rule).
 * @param {HTMLInputElement | HTMLTextAreaElement | null | undefined} el
 * @param {number} scalarMax
 */
export function setScalarMaxLength(el, scalarMax) {
  if (!el || !el.dataset) return;
  const n = Number(scalarMax);
  if (!Number.isFinite(n) || n <= 0) return;
  el.dataset.scalarMax = String(n);
  try { el.maxLength = n * 2; } catch { /* ignore */ }
}

/** Live scalar budget: prefer data-scalar-max when it matches doubled maxLength;
 *  otherwise treat a caller-assigned maxLength as a new scalar budget (SA R1). */
function liveScalarMax(el) {
  const stored = Number(el.dataset.scalarMax);
  const html = el.maxLength;
  if (Number.isFinite(html) && html > 0) {
    if (Number.isFinite(stored) && stored > 0 && html === stored * 2) return stored;
    setScalarMaxLength(el, html);
    return html;
  }
  return Number.isFinite(stored) && stored > 0 ? stored : -1;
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
  // SA I4 (typing path): HTML maxlength is UTF-16 — keep scalar budget, raise
  // maxLength to 2× so astral chars can be typed up to the server Runes limit.
  // L3 (paste scalar counting) is unchanged.
  const declared = el.maxLength;
  if (Number.isFinite(declared) && declared > 0) setScalarMaxLength(el, declared);
  const maxScalars = () => liveScalarMax(el);
  el.addEventListener("paste", (e) => {
    const max = maxScalars();
    if (!Number.isFinite(max) || max < 0) return;
    const clip = e.clipboardData?.getData("text");
    if (clip == null) return;
    e.preventDefault();
    const normalized = normalizePasteClip(clip, mode);
    const start = el.selectionStart ?? el.value.length;
    const end = el.selectionEnd ?? el.value.length;
    // r4b-B5 / F5 / PO I-01 / SA I4: truncate by Unicode scalars, never mid-surrogate.
    const merged = `${el.value.slice(0, start)}${normalized}${el.value.slice(end)}`;
    const next = truncateToMaxScalars(merged, max);
    el.value = next;
    const caret = Math.min(start + normalized.length, next.length);
    try { el.setSelectionRange(caret, caret); } catch { /* ignore */ }
    el.dispatchEvent(new Event("input", { bubbles: true }));
    syncLimitStatus(el, max);
  });
  el.addEventListener("input", () => {
    const max = maxScalars();
    if (!Number.isFinite(max) || max < 0) return;
    const next = truncateToMaxScalars(el.value, max);
    if (next !== el.value) el.value = next;
    syncLimitStatus(el, max);
  });
  // UX-R2-14: create limit-status sibling so aria-describedby never points at a missing id.
  const max = maxScalars();
  if (Number.isFinite(max) && max > 0) ensureLimitStatus(el);
}

/** Truncate to at most `max` Unicode scalars (matches server Runes); never mid-surrogate. */
export function truncateToMaxScalars(text, max) {
  const s = String(text ?? "");
  if (!Number.isFinite(max) || max < 0) return s;
  const chars = [...s];
  if (chars.length <= max) return s;
  return chars.slice(0, max).join("");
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
