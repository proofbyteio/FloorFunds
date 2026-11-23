/**
 * SSE2 L4 / DEC-392: on paste, normalize exactly as OrgFormValidation does for that
 * field before maxlength truncates. Do not collapse internal spaces unless the server
 * stores the value collapsed.
 *
 * Modes (cite server in REPORT.md):
 * - collapse: Normalize() — name, street, city
 * - trim: Email() — trim only
 * - phone: PhoneNumber() — strip whitespace and - . ( )
 * - postal: PostalAsync — trim then strip all whitespace
 *
 * @param {HTMLInputElement | HTMLTextAreaElement | null | undefined} el
 * @param {"collapse"|"trim"|"phone"|"postal"} [mode]
 */

/** DEC-429 PROVISIONAL (PM DEFAULT DEC-241 / Q7): swap when UX finalizes copy. */
export const AT_LIMIT_COPY = "You've reached the character limit for this field.";

/**
 * @param {HTMLInputElement | HTMLTextAreaElement} el
 * @returns {HTMLElement | null}
 */
function ensureLimitStatus(el) {
  if (typeof document === "undefined" || !el || typeof el.insertAdjacentElement !== "function") return null;
  const key = el.id || el.name || "field";
  const statusId = `${key}-limit-status`;
  let status = document.getElementById(statusId);
  if (!status) {
    status = document.createElement("p");
    status.id = statusId;
    status.className = "field__hint field__limit";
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
    if (status.textContent !== AT_LIMIT_COPY) status.textContent = AT_LIMIT_COPY;
    status.hidden = false;
  } else {
    if (status.textContent) status.textContent = "";
    status.hidden = true;
  }
}

export function bindTrimBeforeMaxlength(el, mode = "collapse") {
  // Tests / missing nodes may lack dataset or addEventListener.
  if (!el || !el.dataset || typeof el.addEventListener !== "function") return;
  if (el.dataset.trimMaxBound === "1") return;
  el.dataset.trimMaxBound = "1";
  // SA I4 (typing path): HTML maxlength is UTF-16. Keep a scalar budget in
  // data-scalar-max (defaults to the declared maxLength) and raise maxLength to
  // 2× so astral characters can be typed up to the server Runes limit. Paste
  // scalar counting (L3) is unchanged.
  const declared = el.maxLength;
  const scalarMax = Number.isFinite(declared) && declared > 0 ? declared : -1;
  if (scalarMax > 0) {
    el.dataset.scalarMax = String(scalarMax);
    try { el.maxLength = scalarMax * 2; } catch { /* ignore */ }
  }
  const maxScalars = () => {
    const n = Number(el.dataset.scalarMax);
    return Number.isFinite(n) && n > 0 ? n : -1;
  };
  el.addEventListener("paste", (e) => {
    const max = maxScalars();
    if (!Number.isFinite(max) || max < 0) return;
    const clip = e.clipboardData?.getData("text");
    if (clip == null) return;
    e.preventDefault();
    const normalized = normalizePasteClip(clip, mode);
    const start = el.selectionStart ?? el.value.length;
    const end = el.selectionEnd ?? el.value.length;
    // r4-F5 / r4-I01 / r4-I4: truncate by Unicode scalars, never mid-UTF-16 surrogate.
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
}

/** Truncate to at most `max` Unicode scalars (matches server Runes); never mid-surrogate. */
export function truncateToMaxScalars(text, max) {
  const s = String(text ?? "");
  if (!Number.isFinite(max) || max < 0) return s;
  const chars = [...s];
  if (chars.length <= max) return s;
  return chars.slice(0, max).join("");
}

/** @param {string} clip @param {"collapse"|"trim"|"phone"|"postal"} mode */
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
  let t = raw.trim();
  if (t.length === 0) return "";
  try { t = t.normalize("NFC"); } catch { /* ignore */ }
  return t.replace(/\s+/g, " ");
}
