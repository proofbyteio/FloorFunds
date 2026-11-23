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
export function bindTrimBeforeMaxlength(el, mode = "collapse") {
  // Tests / missing nodes may lack dataset or addEventListener.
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
    // r4-F5 / r4-I01 / r4-I4: truncate by Unicode scalars, never mid-UTF-16 surrogate.
    const merged = `${el.value.slice(0, start)}${normalized}${el.value.slice(end)}`;
    const next = truncateToMaxScalars(merged, max);
    el.value = next;
    const caret = Math.min(start + normalized.length, next.length);
    try { el.setSelectionRange(caret, caret); } catch { /* ignore */ }
    el.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

/** Truncate so UTF-16 length ≤ max without splitting a surrogate pair. */
export function truncateToMaxScalars(text, max) {
  const s = String(text ?? "");
  if (!Number.isFinite(max) || max < 0 || s.length <= max) return s;
  let out = "";
  let units = 0;
  for (const ch of s) {
    const u = ch.length; // 1 BMP, 2 for astral (surrogate pair as one for-of char)
    if (units + u > max) break;
    out += ch;
    units += u;
  }
  return out;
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
