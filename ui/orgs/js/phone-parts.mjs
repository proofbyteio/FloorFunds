// DEC-359 / DEC-369: UI-only split/join for the country-code + national phone boxes.
// Mirrors ui/admin-shell/location-address-options.mjs; kept under /ui/orgs/ because
// the orgs host serves only this folder. API still stores one E.164 string.

/**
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
 * @param {HTMLInputElement | null | undefined} phoneCcEl
 * @param {HTMLInputElement | null | undefined} phoneEl
 * @param {string} stored
 */
export function fillPhoneFields(phoneCcEl, phoneEl, stored) {
  const parts = splitPhoneParts(stored);
  if (phoneCcEl) phoneCcEl.value = parts.cc;
  if (phoneEl) phoneEl.value = parts.national;
}
