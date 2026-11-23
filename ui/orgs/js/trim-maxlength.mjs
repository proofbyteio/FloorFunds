/**
 * SSE2 L4: on paste, trim/collapse whitespace before maxlength truncates.
 * @param {HTMLInputElement | HTMLTextAreaElement | null | undefined} el
 */
export function bindTrimBeforeMaxlength(el) {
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
    const normalized = String(clip).trim().replace(/\s+/g, " ");
    const start = el.selectionStart ?? el.value.length;
    const end = el.selectionEnd ?? el.value.length;
    const next = `${el.value.slice(0, start)}${normalized}${el.value.slice(end)}`.slice(0, max);
    el.value = next;
    const caret = Math.min(start + normalized.length, next.length);
    try { el.setSelectionRange(caret, caret); } catch { /* ignore */ }
    el.dispatchEvent(new Event("input", { bubbles: true }));
  });
}
