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
    const next = `${el.value.slice(0, start)}${normalized}${el.value.slice(end)}`.slice(0, max);
    el.value = next;
    const caret = Math.min(start + normalized.length, next.length);
    try { el.setSelectionRange(caret, caret); } catch { /* ignore */ }
    el.dispatchEvent(new Event("input", { bubbles: true }));
  });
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
