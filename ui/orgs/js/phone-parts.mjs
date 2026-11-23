// DEC-359 / DEC-369 / DEC-392: UI-only split/join for the country-code + national phone boxes.
// Mirrors ui/admin-shell/location-address-options.mjs; kept under /ui/orgs/ because
// the orgs host serves only this folder. API still stores one E.164 string.
// DEC-392: non-+1 split uses a static ITU calling-code longest-prefix table (no new npm dep).

/**
 * ITU-T E.164 calling codes, longest first. +1684 (NANP) matches code "1".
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
 * @param {string} cc
 * @param {string} national
 */
/**
 * True when the calling-code box is +1 (US/CA). Never rewrite other codes — callers
 * must surface a field error instead of silently changing the user's value.
 */
export function isAcceptedCallingCode(cc) {
  let ccNorm = String(cc ?? "").trim().replace(/\s+/g, "") || "+1";
  if (!ccNorm.startsWith("+")) ccNorm = `+${ccNorm.replace(/^\++/, "")}`;
  return ccNorm === "+1";
}

export function joinPhoneParts(cc, national) {
  const natRaw = String(national ?? "").trim();
  if (!natRaw) return "";
  // r4b-B3 / SSE2 I7: never let a national that starts with "+" bypass the country-code box;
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

/** DEC-425 / DEC-445 / DEC-474: NANP E.164 after join. Must stay a subset of the server. */
const NANP_E164 = /^\+1[2-9][0-9]{2}[2-9][0-9]{6}$/;
const PHONE_LENGTH_MSG = "Enter all 10 digits of the phone number, like 415 555 0198.";
const PHONE_NXX_MSG = "Check the area code and number. US and Canada numbers can't start with 0 or 1 in either part.";

/**
 * DEC-425 / DEC-445 / DEC-474: shape of the joined E.164 (`joinPhoneParts` output).
 * Identical rule lives in `ui/admin-shell/org-form-rules.mjs` (shell cannot share this folder at runtime).
 * Length vs NPA/NXX messages are final (DEC-474); PROVISIONAL marker removed for these two.
 */
export function nanpPhoneShapeError(joinedE164) {
  const v = String(joinedE164 ?? "");
  if (NANP_E164.test(v)) return "";
  if (!v.startsWith("+1")) return PHONE_LENGTH_MSG;
  const nat = v.slice(2);
  if (!/^\d+$/.test(nat) || nat.length !== 10) return PHONE_LENGTH_MSG;
  if (nat[0] === "0" || nat[0] === "1" || nat[3] === "0" || nat[3] === "1") {
    return PHONE_NXX_MSG;
  }
  return PHONE_LENGTH_MSG;
}

/**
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
 * If national starts with +, move a complete E.164 into the code + national boxes.
 * UX F2 / PO L1: while the user is still typing ("+4…"), do not mis-split on an
 * incomplete prefix — wait until ITU longest-prefix matches.
 * SA N1 / SSE2 L1: pass { force: true } on submit so autofill without an input
 * event is absorbed before the +1 gate.
 * @param {HTMLInputElement | null | undefined} phoneCcEl
 * @param {HTMLInputElement | null | undefined} phoneEl
 * @param {{ force?: boolean }} [opts]
 */
export function absorbLeadingPlusFromNational(phoneCcEl, phoneEl, opts = {}) {
  if (!phoneEl) return;
  const raw = String(phoneEl.value ?? "").trim();
  if (!raw.startsWith("+")) return;
  const digits = raw.replace(/\D/g, "");
  if (!digits) return; // lone "+"
  const code = matchCallingCode(digits);
  if (!opts.force && !code) return; // incomplete typed prefix like "+4"
  fillPhoneFields(phoneCcEl, phoneEl, raw);
}
