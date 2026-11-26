// S2a P4 screen 9: DOM + fetch for location-sign-in.html. Pure rules live in llc-core.mjs; error copy (approved D-102)
// is in error-copy.mjs. The page never sends oidc_* or secret_ref and shows only secret.set (spec §3.0, D-51).
import { parseRoute, viewerKind, createKind, isDowngrade, buildWrite, buildCreate, METHOD_LABEL, fallbackText, formatPT,
  changeDetails, fieldTarget, ifMatchFrom, limitsFrom, limitsOrFallback, partnerMfaState, PARTNER_MFA_OFF_HINT, errIdFor, limitsTimeout,
  limitsOutcome, locationOutcome, writeOutcome, historyOutcome, ackClearsAttempt, createAckAuthority, classifyCreateGuard, CREATE_GUARD_UNREAD } from "./llc-core.mjs";
import { TOP_LEVEL, FETCH_COPY, FIELD, requestIdText, reasonLengthCopy, reasonHintFallback, REASON_LENGTH_FALLBACK } from "./error-copy.mjs";
import { fillPhoneFields, joinPhoneParts, isAcceptedCallingCode, absorbLeadingPlusFromNational, nanpPhoneShapeError } from "./phone-parts.mjs";
import { bindTrimBeforeMaxlength, setScalarMaxLength } from "./trim-maxlength.mjs";

const $ = (id) => document.getElementById(id);
const body = document.body;
const apiBase = (body.dataset.apiBase || "/api").replace(/\/$/, "");
// limits = { min, max } reason bounds from the API (DEC-107): create from /orgs/login-config/limits, edit from the GET.
// limitsFallback: true when those did not load and limits is REASON_BOUNDS (UX D-108 copy, no numbers) [TLD 2026-11-04 18:35].
const st = { route: null, kind: "unknown", view: null, ifMatch: null, history: null, mode: "loading", limits: null, limitsFallback: false,
  locked: false, historyError: false };
// [TLD 2026-11-05 15:08 item 4; DEC-144] after an UNKNOWN write outcome Save / Create stays locked until it is reconciled.
// Edit: the lock lives in this page (st.locked); the only way to a new form is a reload, whose fresh successful GET of the
// saved location is shown in view mode for the user to inspect before a deliberate Change (the draft is never stored or
// replayed), so the reload itself is the reconciliation. Create: the unresolved attempt is kept in localStorage (survives
// reload and sign-in). It is cleared only by an explicit acknowledgement of THAT attempt. A UI lock is not a duplicate
// guarantee (other browsers / devices) and is not distributed deduplication.
const pendingKey = (op, id) => `llc.unconfirmed.${op}.${id}`;
function pendingGet(k) { try { return globalThis.localStorage.getItem(k); } catch { return CREATE_GUARD_UNREAD; } }
function pendingSet(k) {
  const rec = { attemptId: globalThis.crypto.randomUUID(), startedAt: new Date().toISOString() };
  try { globalThis.localStorage.setItem(k, JSON.stringify(rec)); } catch { /* still locked in this page */ }
  return rec;
}
// The token this blocked page is offering to acknowledge: an attempt id, or the exact legacy timestamp it read.
// A newer stored value must not match it. localStorage cannot make the later remove atomic with this read.
let shownAttemptId = null;

function setLimits(fromServer) {
  st.limitsFallback = !fromServer;
  st.limits = fromServer ?? limitsOrFallback(null);
  // Reason maxlength = this partner's configured max from GET limits (fallback REASON_BOUNDS.max = 500).
  // DEC-430 / SA R1: keep data-scalar-max in sync so paste uses the live budget.
  if ($("reason") && st.limits) setScalarMaxLength($("reason"), st.limits.max);
}

function show(el, on) { if (!el) return; el.hidden = !on; }
function text(el, s) { el.textContent = s ?? ""; }
/** UX F1: keep .btn-primary__press so gold fill and DEC-236 press stay intact. */
function setPrimaryLabel(btn, label) {
  if (!btn) return;
  const press = btn.querySelector(".btn-primary__press");
  if (press) press.textContent = label;
  else text(btn, label);
}

// Every call is bounded and never follows a redirect:
// - redirect: "manual" (limits + location GET: TLD 2026-11-04 21:11 Q2; history GET /changes, PUT and POST: TLD 2026-11-05
//   07:54 fetch hardening). A 3xx (same-site or cross-site, e.g. to login.microsoftonline.com) answers as opaque
//   (res.type "opaqueredirect") and is never followed.
// - an abort after timeoutMs (limits GET: TLD 18:35 item 4; location GET: TLD 21:11 Q3; history GET and the writes: TLD 07:54).
//   An abort answers like a failed fetch (status null) plus timedOut: true, also when it lands while the body is read, so a
//   write that timed out is never read as an answer. Callers tell a timeout apart from a network failure by timedOut.
async function api(method, path, { json, ifMatch, timeoutMs } = {}) {
  const headers = { Accept: "application/json" };
  if (json !== undefined) headers["Content-Type"] = "application/json";
  if (ifMatch) headers["If-Match"] = ifMatch;
  const ac = new AbortController();
  const timer = setTimeout(() => ac.abort(), timeoutMs);
  const aborted = new Promise((_, reject) => ac.signal.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError")), { once: true }));
  aborted.catch(() => {});
  const failed = () => ({ status: null, body: null, requestId: null, etag: null, json: false, redirected: false, opaque: false, timedOut: ac.signal.aborted });
  try {
    let res;
    try {
      res = await fetch(apiBase + path, { method, headers, body: json === undefined ? undefined : JSON.stringify(json),
        credentials: "same-origin", cache: "no-store", signal: ac.signal, redirect: "manual" });
    } catch {
      return failed();
    }
    let data = null;
    const ct = res.headers.get("Content-Type") || "";
    const isJson = ct.includes("json");
    // [TLD 2026-11-05 16:00] the body read races the abort, so a body that would still arrive after the bound is never read
    // as an answer (an obsolete late completion is ignored, whatever the body stream does on abort).
    if (isJson) { try { data = await Promise.race([res.json(), aborted]); } catch { if (ac.signal.aborted) return failed(); data = null; } }
    return { status: res.status, body: data, requestId: res.headers.get("X-Request-ID"), etag: res.headers.get("ETag"), json: isJson, redirected: res.redirected, opaque: res.type === "opaqueredirect", timedOut: false };
  } finally {
    clearTimeout(timer);
  }
}
// GETs: the test hook __llcLimitsTimeoutMs (as before); writes: __llcWriteTimeoutMs. Both default to LIMITS_TIMEOUT_MS (10 s).
const getTimeout = () => limitsTimeout(globalThis.__llcLimitsTimeoutMs);
const writeTimeout = () => limitsTimeout(globalThis.__llcWriteTimeoutMs);

// ---------- banners and field errors ----------
const BANNERS = ["banner-loading", "banner-viewonly", "banner-saved", "banner-conflict", "banner-tenant", "banner-error", "banner-downgrade"];
function hideErrors() {
  for (const id of ["banner-conflict", "banner-tenant", "banner-error", "banner-saved"]) show($(id), false);
  for (const el of document.querySelectorAll("[data-request-id]")) { text(el, ""); show(el, false); }
  for (const id of ["lname", "dname", "tenant", "reason", "fallback", "mfa", "client-id",
    "create-line1", "create-line2", "create-city", "create-region", "create-postal",
    "create-phone", "create-phone-cc", "create-email", "create-tz"]) clearFieldError(id);
}
// [SSE2 7b90e26f LOW-1] the same field -> slot mapping as setFieldError (errIdFor; mfa -> fallback-err); removes only that id.
function clearFieldError(id) {
  const eid = errIdFor(id);
  const input = $(id), err = $(eid);
  if (input) { input.removeAttribute("aria-invalid"); input.setAttribute("aria-describedby", (input.getAttribute("aria-describedby") || "").split(" ").filter(x => x && x !== eid).join(" ")); }
  if (err) { text(err, ""); show(err, false); }
}
function setFieldError(id, msg) {
  const errId = errIdFor(id);
  const input = $(id), err = $(errId);
  if (!err) return false;
  // SA N2: append distinct messages on the same control (server may map several
  // fields onto one slot). Skip an identical line so keystrokes / Copy do not double it.
  const cur = (err.textContent || "").trim();
  if (!cur) text(err, msg);
  else if (!cur.includes(msg)) text(err, cur + " " + msg);
  show(err, true);
  if (input) {
    input.setAttribute("aria-invalid", "true");
    const d = (input.getAttribute("aria-describedby") || "").split(" ").filter(Boolean);
    if (!d.includes(errId)) input.setAttribute("aria-describedby", [errId, ...d].join(" "));
  }
  return true;
}
function showBanner(id, requestId) {
  const b = $(id);
  // D-102: "Request ID: <id>" on its own last line (orgs.css .request-id); hidden when there is no id.
  for (const el of b.querySelectorAll("[data-request-id]")) { text(el, requestIdText(requestId)); show(el, !!requestId); }
  show(b, true);
  b.focus();
}
function showError(copyKey, requestId, code) {
  const c = TOP_LEVEL[copyKey] ?? FETCH_COPY[copyKey] ?? TOP_LEVEL.other; // FETCH_COPY: page-side outcomes (TLD 2026-11-05 07:54)
  text($("banner-error-title"), c.title);
  text($("banner-error-text"), c.text);
  $("banner-error").dataset.error = code ?? String(copyKey);
  showBanner("banner-error", requestId);
}
function errorKey(r) {
  if (r.status === null) return "network";
  if (r.status === 401) return "401";
  if (r.status >= 500) return "500";
  const code = r.body && typeof r.body.error === "string" ? r.body.error : null;
  return code && TOP_LEVEL[code] ? code : "other";
}

// ---------- rendering ----------
/** DEC-587 / DEC-625 / DEC-626: partner chip never shows the raw partner id.
 * While the name loads or if the fetch fails, the chip is exactly "Partner Admin".
 * On 200 with a name: "Partner Admin: {name}". */
async function fillPartnerChipName(partnerId, nameEl) {
  if (!nameEl || !partnerId) return;
  try {
    const r = await api("GET", `/orgs/partners/${encodeURIComponent(partnerId)}`, { timeoutMs: getTimeout() });
    if (r.status === 200 && r.body?.name) {
      nameEl.textContent = `Partner Admin: ${r.body.name}`;
      nameEl.title = r.body.name;
    }
    // non-200 / missing name: leave exactly "Partner Admin"
  } catch { /* leave exactly "Partner Admin" */ }
}

function setChip(kind, partnerId) {
  const t = { super: "Super Admin", partner: "Partner Admin", viewonly: "View only (org:V)" }[kind];
  if (!t) { show($("role-chip"), false); return; }
  const el = $("role-chip-text");
  if (kind === "partner") {
    // DEC-625/626: never put partnerId in the chip; start as exactly "Partner Admin".
    text(el, t);
    void fillPartnerChipName(partnerId, el);
  } else text(el, t);
  show($("role-chip"), true);
}
/** UX N5: hide the role chip until access is known (and on 401/403). */
function hideChip() { show($("role-chip"), false); }

/** UX N2: next-step links under the 401 / 403 create banners. */
function showAccessNextStep(kind) {
  let row = $("access-next-row");
  if (!row) {
    row = document.createElement("p");
    row.id = "access-next-row";
    row.className = "action-row";
    const banner = $("banner-error");
    banner?.parentElement?.insertBefore(row, banner.nextSibling);
  }
  row.replaceChildren();
  if (kind === "401") {
    const a = document.createElement("a");
    a.className = "button button--secondary";
    a.href = "/signin";
    a.id = "access-sign-in";
    a.dataset.testid = "access-sign-in";
    a.textContent = "Sign in";
    row.append(a);
  } else {
    const back = document.createElement("button");
    back.type = "button";
    back.className = "button button--secondary";
    back.id = "access-go-back";
    back.dataset.testid = "access-go-back";
    back.textContent = "Go back";
    back.addEventListener("click", () => {
      if (history.length > 1) history.back();
      else location.assign(location.pathname.replace(/\/locations\/new\/?$/, "") || "/");
    });
    row.append(back);
  }
  show(row, true);
}
function hideAccessNextStep() { show($("access-next-row"), false); }
function renderCurrent(v, saved) {
  text($("cur-h-text"), saved ? "New setting" : "Current setting");
  text($("cur-method"), METHOD_LABEL[v.provider_kind] ?? v.provider_kind);
  text($("cur-mfa"), v.mfa_required ? "Yes" : "No");
  text($("cur-fallback"), fallbackText(v));
  const cc = $("cur-changed");
  cc.replaceChildren(document.createTextNode(`${formatPT(v.updated_at)} PT by `));
  const who = document.createElement("span"); who.className = "mono"; who.textContent = v.updated_by;
  cc.append(who);
}
function renderConnection(v) {
  // Super Admin only (C1/D-51): read-only, never the secret value, no date (V11-ROTATEDAT).
  text($("conn-authority"), v.oidc_authority ?? "Not set");
  text($("conn-client"), v.oidc_client_id ?? "Not set");
  text($("conn-secret"), v.secret && v.secret.set === true ? "Set" : "Not set");
}
function renderHistory(items) {
  const rows = items.map(c => {
    const tr = document.createElement("tr");
    tr.dataset.changeId = c.change_id;
    const cells = [formatPT(c.at), "auth.provider.changed", c.actor_user_id,
      changeDetails(c) + (c.reason ? `. Reason: ${c.reason}` : "")];
    cells.forEach((s, i) => { const td = document.createElement("td"); if (i === 1 || i === 2) td.className = "mono"; td.textContent = s; tr.append(td); });
    return tr;
  });
  $("history-rows").replaceChildren(...rows);
}
function title(s) { text($("title"), s); document.title = s; }

function setMode(mode) {
  st.mode = mode;
  body.dataset.state = mode;
  const k = st.kind, edit = mode === "edit" || mode === "create";
  show($("banner-loading"), false);
  show($("banner-viewonly"), k === "viewonly");
  show($("card-current"), (mode === "view" || mode === "saved") && !!st.view);
  show($("row-change"), mode === "view" && (k === "super" || k === "partner"));
  show($("card-connection"), k === "super" && mode !== "create" && !!st.view);
  show($("form"), edit);
  show($("card-history"), (k === "super" || k === "partner") && (st.history !== null || st.historyError)
    && (mode === "view" || mode === "saved" || (mode === "edit" && k === "partner")));
  const name = st.view ? st.view.name : "";
  if (mode === "create") title("Create location");
  else if (mode === "edit") title(`${isDowngrade(st.view, readForm()) && k === "super" ? "Lower sign-in security" : "Edit sign-in method"}: ${name}`);
  else if (st.view) title(`Sign-in method: ${name}`);
  setPrimaryLabel($("btn-save"), mode === "create" ? "Create location" : "Save");
  if (edit) syncForm(); else delete body.dataset.partnerState;
}

// ---------- form ----------
function readForm() {
  const m = document.querySelector('input[name="method"]:checked');
  return { method: m ? m.value : null, displayName: $("dname").value, tenant: $("tenant").value,
    mfa: $("mfa").checked, fallback: $("fallback").checked, reason: $("reason").value,
    mfa_required: $("mfa").checked, allow_db_fallback: m && m.value === "entra" ? $("fallback").checked : false };
}
function fillForm(v) {
  $("m-db").checked = v.provider_kind === "database";
  $("m-entra").checked = v.provider_kind === "entra";
  $("dname").value = v.display_name ?? "";
  $("tenant").value = (v.entra_allowed_tenant_ids ?? [])[0] ?? "";
  $("mfa").checked = v.mfa_required === true;
  $("fallback").checked = v.allow_db_fallback === true;
  $("reason").value = "";
  $("lname").value = v.name ?? "";
}
function lockFor(input, locked, hint, hintText) {
  // Partner Admin: aria-disabled, still focusable, consequence in the described hint (MK9 partner-edit).
  if (locked) input.setAttribute("aria-disabled", "true"); else input.removeAttribute("aria-disabled");
  text($(hint), hintText);
}
function syncForm() {
  const f = readForm(), entra = f.method === "entra", create = st.mode === "create", k = st.kind;
  show($("f-lname"), create);
  show($("f-client"), create);
  // DEC-352 Q4: contact fields + Copy from client on create for Super Admin and Partner Admin.
  // DEC-361: editable address boxes on the same create path.
  const canCopy = create && (k === "super" || k === "partner");
  show($("f-create-address"), canCopy);
  show($("f-create-contact"), canCopy);
  show($("f-tenant"), entra);
  show($("c-fallback"), entra);
  const before = create ? null : st.view;
  if (k === "super") {
    delete body.dataset.partnerState;
    lockFor($("mfa"), false, "mfa-hint", "Turning this off lowers security: Super Admin only, with a reason.");
    lockFor($("fallback"), false, "fb-hint", "Off by default. Turning this on lowers security: Super Admin only, with a reason.");
    const down = isDowngrade(before, f);
    show($("banner-downgrade"), down);
    show($("f-reason"), down || create);
    // UX F13: required asterisk only when a reason is actually required (downgrade), not on create-by-default.
    const reasonRequired = down;
    show($("reason-req"), reasonRequired);
    show($("reason-req-sr"), reasonRequired);
    // UX D-106 (md5 2b17464c): "{min} to {max} characters. Saved in the audit log." with the API's numbers (DEC-107).
    // Fallback limits: UX D-108 (md5 9318c2f8) hint, no length sentence [TLD 2026-11-04 18:35 / 18:37]; Edit shows only
    // "Saved in the audit log." (UX D-109, md5 1cab5e82) [TLD 2026-11-04 20:18 / 21:11] (reasonHintFallback, error-copy.mjs).
    const len = st.limits ? `${st.limits.min} to ${st.limits.max} characters. ` : "";
    text($("reason-hint"), st.limitsFallback ? reasonHintFallback(create) : len + (create ? "Saved in the audit log. Required only if you turn off the second step or turn on backup sign-in."
      : "Saved in the audit log."));
  } else {
    // Locks only the downgrade direction relative to the SAVED value (create: relative to MFA on / backup off).
    // MFA back on [Confirmed DEC-106, Mohanraj PM t145u] = UX D-106 `partner-mfa-off` (md5 2b17464c): while the saved value is
    // off the checkbox is enabled with the D-106 hint; ticking needs no reason (no reason field, no downgrade banner) and
    // unticking before Save only undoes the edit. Once saved on, it is the partner-edit lock again.
    // Backup sign-in back off for a Partner Admin (allowed by the API, spec §4 / §6): Confirmed DEC-118/120/121 (own partner only; no reason needed).
    const ps = partnerMfaState(before);
    body.dataset.partnerState = ps;
    const mfaLocked = ps !== "partner-mfa-off";
    const fbLocked = before ? before.allow_db_fallback === false : true;
    lockFor($("mfa"), mfaLocked, "mfa-hint", mfaLocked ? "Only a Super Admin can turn this off." : PARTNER_MFA_OFF_HINT);
    lockFor($("fallback"), fbLocked, "fb-hint", fbLocked ? "Only a Super Admin can turn this on." : "");
    show($("banner-downgrade"), false);
    show($("f-reason"), false);
  }
  if (st.mode === "edit") title(`${k === "super" && isDowngrade(before, f) ? "Lower sign-in security" : "Edit sign-in method"}: ${st.view.name}`);
}
for (const id of ["mfa", "fallback"]) {
  $(id).addEventListener("click", (e) => { if (e.currentTarget.getAttribute("aria-disabled") === "true") e.preventDefault(); });
}
for (const el of [$("m-db"), $("m-entra"), $("mfa"), $("fallback")]) el.addEventListener("change", syncForm);

function showReadError(r, kind) {
  // The old error401 kind forced this read to look like a verified 401. It is not returned. Restoring it shows that banner.
  if (kind === "error401") { applyErrors({ ...r, status: 401 }); return; }
  // An unexpected redirect is a load failure. TOP_LEVEL.other is the existing generic page error (D-102, TLD 15:08 item 2).
  if (r && (r.opaque || r.redirected || (r.status >= 300 && r.status < 400))) { showError("other", r.requestId, "other"); return; }
  // DEC-482: plain load / load failure must never show "Nothing was saved" (save-only copy).
  if (r && (r.status === 403 || (r.body && (r.body.error === "forbidden" || r.body.error === "not_super_admin")))) {
    // DEC-520: Access denied (403) — hide the role badge on every such page/state.
    hideChip();
    const code = r.body && r.body.error === "not_super_admin" ? "not_super_admin" : "forbidden";
    const loadKey = code === "not_super_admin" ? "load_not_super_admin" : "load_forbidden";
    showError(loadKey, r.requestId, code);
    return;
  }
  applyErrors(r);
}
function applyErrors(r) {
  const key = errorKey(r);
  // DEC-520: Sign in required (401) and Access denied (403) — hide the role badge.
  if (r.status === 401 || r.status === 403) hideChip();
  if (r.status === 409) { showBanner("banner-conflict", r.requestId); return; }
  if (r.status === 422 && r.body && Array.isArray(r.body.fields)) {
    let tenantTaken = false, first = null;
    for (const fe of r.body.fields) {
      const target = fieldTarget(fe.field);
      if (fe.code === "tenant_bound_elsewhere") {
        tenantTaken = true;
        setFieldError("tenant", "This tenant ID is already linked to another partner, so it can't be used here.");
        first ??= "tenant";
        continue;
      }
      // UX F3 / SSE2 L1: org address sentences arrive as fields[].code; show them, not "Check this field."
      const msg = fe.code === "reason_length" && st.limits ? (st.limitsFallback ? REASON_LENGTH_FALLBACK : reasonLengthCopy(st.limits.min, st.limits.max))
        : (FIELD[fe.code] ?? (typeof fe.code === "string" && /\s/.test(fe.code) ? fe.code : FIELD.other));
      if (target && setFieldError(target, msg)) first ??= target;
    }
    if (tenantTaken) showBanner("banner-tenant", r.requestId); else showError("validation_failed", r.requestId, "validation_failed");
    return;
  }
  if (r.status === 400 && r.body && r.body.error === "reason_required") {
    show($("f-reason"), true);
    setFieldError("reason", FIELD.reason_required);
  }
  showError(key, r.requestId, r.body && r.body.error);
}

$("form").addEventListener("submit", async (e) => {
  e.preventDefault();
  if (st.locked) return; // [TLD 15:08 item 4] locked after an UNKNOWN outcome: no second write from this page
  // [TLD 16:00 / DEC-144] the Create guard is re-read at submit: another tab / a restored page may have recorded an unresolved create.
  if (st.mode === "create" && classifyCreateGuard(pendingGet(pendingKey("create", st.route.partnerId))).present) { await enterCreateBlocked(); return; }
  hideErrors();
  const f = readForm();
  const btn = $("btn-save");
  btn.setAttribute("aria-disabled", "true");
  try {
    // [TLD 2026-11-05 15:08, supersedes TLD 07:54] writeOutcome: "unknown" (timeout of headers or body, transport failure,
    // unusable answer, unexpected 3xx / opaqueredirect, 5xx) -> never saved / never "nothing saved", no retry, Save / Create
    // locked; "session" (401 only) -> the verified sign-in copy, not the unknown lock; "rejected" (contract 4xx) -> the error.
    if (st.mode === "create") {
      const clientId = ($("client-id")?.value || "").trim();
      if (!clientId) {
        setFieldError("client-id", "Select a client.");
        showError("validation_failed", null, "validation_failed");
        return;
      }
      const clientRes = await api("GET", `/orgs/clients/${encodeURIComponent(clientId)}`, { timeoutMs: getTimeout() });
      if (clientRes.status !== 200 || !clientRes.body?.address) {
        setFieldError("client-id", "Select a client.");
        showError("validation_failed", clientRes.requestId, "validation_failed");
        return;
      }
      // DEC-361: street/city/region/postal from the editable boxes (prefilled from client).
      // Phone, email, time zone from the form only — never auto-copied (DEC-352 Q4 / DEC-145).
      const country = ($("create-country")?.value || clientRes.body.address?.country || "").trim();
      // SA N1 / SSE2 L1: absorb a national leading '+' into the code box BEFORE the +1 gate
      // (autofill may set the national box without firing input).
      absorbLeadingPlusFromNational($("create-phone-cc"), $("create-phone"), { force: true });
      // r4b-B3 / UX F1: do not rewrite non-+1 codes — field-error on the code box and stop.
      const ccRaw = $("create-phone-cc")?.value || "+1";
      if (!isAcceptedCallingCode(ccRaw)) {
        clearFieldError("create-phone-cc");
        clearFieldError("create-phone");
        setFieldError("create-phone-cc", "Use +1 for US or Canada numbers.");
        showError("validation_failed", null, "validation_failed");
        return;
      }
      // DEC-369: join cc + national into one E.164 string; no API/DB change for DEC-359.
      // DEC-425 / DEC-445 / R2-15: same letter + NANP checks as shell phoneError (DEC-563 general msg).
      const phoneJoined = joinPhoneParts($("create-phone-cc")?.value || "+1", $("create-phone")?.value || "");
      if (!String(phoneJoined).trim()) {
        clearFieldError("create-phone-cc");
        clearFieldError("create-phone");
        setFieldError("create-phone", "Enter a phone number.");
        showError("validation_failed", null, "validation_failed");
        return;
      }
      // Letters / ext → DEC-563 general sentence (shell org-form-rules.phoneError); not DEC-474 length text.
      if (/[A-Za-z]/.test(phoneJoined) || /ext/i.test(phoneJoined)) {
        clearFieldError("create-phone-cc");
        clearFieldError("create-phone");
        setFieldError("create-phone", "Enter a valid phone number for the selected country.");
        showError("validation_failed", null, "validation_failed");
        return;
      }
      const phoneShape = nanpPhoneShapeError(phoneJoined);
      if (phoneShape) {
        clearFieldError("create-phone-cc");
        clearFieldError("create-phone");
        setFieldError("create-phone", phoneShape);
        showError("validation_failed", null, "validation_failed");
        return;
      }
      const address = {
        address_line_1: ($("create-line1")?.value || "").trim(),
        address_line_2: ($("create-line2")?.value || "").trim(),
        city: ($("create-city")?.value || "").trim(),
        country,
        region: ($("create-region")?.value || "").trim(),
        postal_code: ($("create-postal")?.value || "").trim(),
        phone: phoneJoined,
        phone_country: country,
        email: ($("create-email")?.value || "").trim(),
        time_zone: ($("create-tz")?.value || "").trim(),
      };
      const r = await api("POST", "/orgs/locations", {
        json: buildCreate(st.route.partnerId, $("lname").value, f, { clientId, address }),
        timeoutMs: writeTimeout(),
      });
      const w = writeOutcome(r, 201);
      if (w.kind === "ok") {
        location.assign(location.pathname.replace(/locations\/new\/?$/, `locations/${encodeURIComponent(r.body.location_id)}/sign-in`) + "#saved");
        return;
      }
      await writeFailed(w, r);
    } else {
      const r = await api("PUT", `/orgs/locations/${encodeURIComponent(st.route.locationId)}/login-config`, { json: buildWrite(f), ifMatch: st.ifMatch, timeoutMs: writeTimeout() });
      const w = writeOutcome(r, 200);
      if (w.kind === "ok") {
        st.view = r.body; st.ifMatch = ifMatchFrom(r.etag, r.body.row_version);
        // [TLD 15:08 item 5] the save is confirmed; a failed history GET does not change that (soft history-only error).
        const { ho } = await loadHistory();
        st.historyError = ho.kind !== "ok";
        afterSaved();
        return;
      }
      await writeFailed(w, r);
    }
  } finally { if (!st.locked) btn.removeAttribute("aria-disabled"); }
});
function lockUnknown() {
  st.locked = true;
  $("btn-save").setAttribute("aria-disabled", "true");
  if (st.mode === "create") pendingSet(pendingKey("create", st.route.partnerId));
}
async function writeFailed(w, r) {
  if (w.kind === "unknown") {
    lockUnknown();
    // [DEC-144] a write 3xx is UNKNOWN and does not by itself assert session expiry. The Create sign-in sentence is added
    // only when the permission read below returns 401. [DEC-144 gap 3] Edit uses the same uncertainty sentence as a timeout.
    if (st.mode === "create") { await enterCreateBlocked(); return; }
    showError(w.session ? "write_unconfirmed_session" : "write_unconfirmed", r.requestId, w.session ? "write_unconfirmed_session" : "write_unconfirmed");
    return;
  }
  applyErrors(w.kind === "session" ? { ...r, status: 401 } : r);
}
function showStaleAttempt() {
  text($("create-recovery-note"), "This page was showing an older attempt. It was not cleared.");
  show($("create-recovery-note"), true);
}
function clearMatchingAttempt(key) {
  // Re-read immediately before the remove. This is not an atomic compare-and-delete.
  if (!ackClearsAttempt(pendingGet(key), shownAttemptId)) { showStaleAttempt(); return false; }
  try { globalThis.localStorage.removeItem(key); } catch { /* the click still must not POST */ }
  shownAttemptId = null;
  st.locked = false;
  return true;
}
// [DEC-144] Create outcome UNKNOWN: the form stays hidden. Recovery controls appear only when the reason-bounds
// read proves Super Admin or own-partner Partner Admin (bounds_editor for this partner) AND the stored value is
// an attempt id or the exact legacy timestamp this page just read. A missing bounds row is not a refusal and is
// not proof. A timestamp is not proof. Checking the box alone does nothing. Neither button sends a POST.
function showCreateBlocked(authority) {
  st.locked = true;
  show($("banner-loading"), false);
  show($("form"), false);
  show($("create-reported"), false);
  const session = authority === "session";
  const k = session ? "create_unconfirmed_blocked_session" : "create_unconfirmed_blocked";
  showError(k, null, k);
  body.dataset.state = "blocked";
  body.dataset.createAck = authority;
  const classified = classifyCreateGuard(pendingGet(pendingKey("create", st.route.partnerId)));
  shownAttemptId = classified.acknowledgeable ? classified.token : null;
  const allow = authority === "allow" && shownAttemptId !== null;
  show($("create-recovery"), allow);
  if ($("ack-missing")) $("ack-missing").checked = false;
  show($("create-recovery-note"), false);
}
async function readCreateAuthority() {
  const partnerId = st.route.partnerId;
  const r = await api("GET", `/orgs/partners/${encodeURIComponent(partnerId)}/login-config/reason-bounds`, { timeoutMs: getTimeout() });
  return createAckAuthority(r, partnerId).kind;
}
async function enterCreateBlocked() {
  showCreateBlocked("pending");
  let authority = "unknown";
  try { authority = await readCreateAuthority(); } catch { authority = "unknown"; }
  showCreateBlocked(authority);
}
async function loadCreateClients() {
  const sel = $("client-id");
  if (!sel) return;
  sel.replaceChildren();
  const blank = document.createElement("option");
  blank.value = "";
  blank.textContent = "Select a client";
  sel.append(blank);
  // DEC-391(a): page through GET /orgs/clients status=active so every active client is listed
  // and inactive clients never appear in the create picker (API page_size 10).
  const items = [];
  let page = 1;
  let total = Infinity;
  let pageFailed = false;
  while (items.length < total && page <= 1000) {
    const r = await api("GET", `/orgs/clients?partner_id=${encodeURIComponent(st.route.partnerId)}&status=active&page=${page}&sort=name&dir=asc`, { timeoutMs: getTimeout() });
    if (r.status !== 200 || !Array.isArray(r.body?.items)) {
      pageFailed = true;
      break;
    }
    for (const row of r.body.items) {
      if (row && row.status && row.status !== "active") continue;
      items.push(row);
    }
    total = Number.isFinite(Number(r.body.total)) ? Number(r.body.total) : items.length;
    if (r.body.items.length === 0) break;
    page += 1;
  }
  for (const row of items) {
    const o = document.createElement("option");
    o.value = row.client_id;
    o.textContent = row.name || row.client_id;
    sel.append(o);
  }
  // DEC-392: load failure is not a submit — never "Check the highlighted fields / Nothing was saved."
  const loadErr = $("clients-load-error");
  const retryBtn = $("clients-retry");
  if (loadErr) show(loadErr, false);
  if (pageFailed) {
    const partial = items.length > 0;
    // UX F5: one sentence only — under the field with retry; no banner + field + line triple.
    const msg = partial
      ? (FETCH_COPY.clients_partial?.title || "Couldn't load all clients. The list may be incomplete.")
      : "Couldn't load clients.";
    clearFieldError("client-id");
    show($("banner-error"), false);
    if (loadErr) {
      show(loadErr, true);
      if (retryBtn) {
        loadErr.replaceChildren(document.createTextNode(msg + " "), retryBtn);
      } else {
        text(loadErr, msg + " Try again.");
      }
    }
  } else {
    clearFieldError("client-id");
    if (items.length === 0) {
      const hint = $("client-hint");
      if (hint) text(hint, "No active clients for this partner.");
    }
    sel.focus();
  }
  if (items.length === 1) sel.value = items[0].client_id;
  clearCreateContact();
  if (sel.value) await onCreateClientChange();
  return !pageFailed;
}

function clearCreateAddress() {
  if ($("create-line1")) $("create-line1").value = "";
  if ($("create-line2")) $("create-line2").value = "";
  if ($("create-city")) $("create-city").value = "";
  if ($("create-country")) $("create-country").value = "";
  if ($("create-postal")) {
    $("create-postal").value = "";
    setScalarMaxLength($("create-postal"), 10);
  }
  const region = $("create-region");
  if (region) {
    region.replaceChildren();
    const blank = document.createElement("option");
    blank.value = "";
    blank.textContent = "Select a state or province";
    region.append(blank);
  }
}

function clearCreateContact() {
  clearCreateAddress();
  if ($("create-phone-cc")) $("create-phone-cc").value = "+1";
  if ($("create-phone")) $("create-phone").value = "";
  if ($("create-email")) $("create-email").value = "";
  const tz = $("create-tz");
  if (tz) {
    tz.replaceChildren();
    const blank = document.createElement("option");
    blank.value = "";
    blank.textContent = "Select a time zone";
    tz.append(blank);
  }
  st.createClient = null;
}

/** PO N-01: live region must describe the latest client action (not a stale Copy line). */
function setCopyClientStatus(msg) {
  const status = $("copy-client-status");
  if (!status) return;
  text(status, "");
  if (!msg) return;
  requestAnimationFrame(() => { text(status, msg); });
}

async function fillCreateRegions(country, selected) {
  const region = $("create-region");
  if (!region) return;
  region.replaceChildren();
  const blank = document.createElement("option");
  blank.value = "";
  blank.textContent = country ? "Select a state or province" : "Select a client first";
  region.append(blank);
  if (!country) return;
  const r = await api("GET", `/lookups/regions?country=${encodeURIComponent(country)}`, { timeoutMs: getTimeout() });
  if (r.status !== 200 || !Array.isArray(r.body?.regions)) {
    // UX F6: retry control (not "Try again." with nothing to click).
    clearFieldError("create-region");
    setFieldError("create-region", "Couldn't load states and provinces.");
    ensureLookupRetry("create-region", () => fillCreateRegions(country, selected));
    return;
  }
  const rows = r.body.regions;
  for (const row of rows) {
    const code = row.code || "";
    if (!code) continue;
    const o = document.createElement("option");
    o.value = code;
    o.textContent = row.label || code;
    region.append(o);
  }
  if (selected && [...region.options].some((o) => o.value === selected)) region.value = selected;
}

async function applyCreatePostalMax(country) {
  const postal = $("create-postal");
  if (!postal) return;
  let max = country === "CA" ? 7 : 10;
  if (country) {
    const r = await api("GET", `/lookups/postal-rule?country=${encodeURIComponent(country)}`, { timeoutMs: getTimeout() });
    if (r.status === 200 && Number.isInteger(r.body?.max_length)) max = r.body.max_length;
  }
  setScalarMaxLength(postal, max);
}

async function fillCreateAddressFromClient(a) {
  if (!a) return;
  if ($("create-line1")) $("create-line1").value = a.address_line_1 ?? "";
  if ($("create-line2")) $("create-line2").value = a.address_line_2 ?? "";
  if ($("create-city")) $("create-city").value = a.city ?? "";
  if ($("create-country")) $("create-country").value = a.country ?? "";
  if ($("create-postal")) $("create-postal").value = a.postal_code ?? "";
  await applyCreatePostalMax(a.country || "");
  await fillCreateRegions(a.country || "", a.region || "");
}

async function fillCreateTimeZones(country, selected) {
  const tz = $("create-tz");
  if (!tz) return;
  tz.replaceChildren();
  const blank = document.createElement("option");
  blank.value = "";
  blank.textContent = country ? "Select a time zone" : "Select a client first";
  tz.append(blank);
  const hint = $("create-tz-hint");
  if (hint) {
    // UX F11: drop the "Select a client first…" line once zones are available.
    text(hint, country
      ? "Choose the time zone for this location."
      : "Select a client first, or use Copy from client.");
  }
  if (!country) return;
  const r = await api("GET", `/lookups/time-zones?country=${encodeURIComponent(country)}`, { timeoutMs: getTimeout() });
  if (r.status !== 200 || !Array.isArray(r.body?.time_zones)) {
    // UX F6: retry control (not "Try again." with nothing to click).
    clearFieldError("create-tz");
    setFieldError("create-tz", "Couldn't load time zones.");
    ensureLookupRetry("create-tz", () => fillCreateTimeZones(country, selected));
    return;
  }
  const rows = r.body.time_zones;
  for (const row of rows) {
    const id = row.value || "";
    if (!id) continue;
    const o = document.createElement("option");
    o.value = id;
    o.textContent = row.label || id;
    tz.append(o);
  }
  if (selected && [...tz.options].some((o) => o.value === selected)) tz.value = selected;
}

async function onCreateClientChange() {
  // DEC-511: changing the selected client keeps whatever the user typed and never
  // auto-replaces any field. Copy from client (DEC-352) still copies on demand.
  // Before (tip lines 717–740): cleared contact, filled address/time zone, status line.
  // After: load client detail into st.createClient only; no clear, no fill, no status.
  setCopyClientStatus("");
  const clientId = ($("client-id")?.value || "").trim();
  if (!clientId) {
    st.createClient = null;
    return;
  }
  const clientRes = await api("GET", `/orgs/clients/${encodeURIComponent(clientId)}`, { timeoutMs: getTimeout() });
  if (clientRes.status !== 200 || !clientRes.body?.address) {
    const c = FETCH_COPY.client_detail_unavailable;
    clearFieldError("client-id");
    setFieldError("client-id", c.title);
    showError("client_detail_unavailable", clientRes.requestId, "client_detail_unavailable");
    return;
  }
  st.createClient = clientRes.body;
}

async function copyContactFromClient() {
  const clientId = ($("client-id")?.value || "").trim();
  if (!clientId) {
    setFieldError("client-id", "Select a client.");
    return;
  }
  const clientRes = st.createClient?.client_id === clientId
    ? { status: 200, body: st.createClient, requestId: null }
    : await api("GET", `/orgs/clients/${encodeURIComponent(clientId)}`, { timeoutMs: getTimeout() });
  if (clientRes.status !== 200 || !clientRes.body?.address) {
    const c = FETCH_COPY.client_detail_unavailable;
    clearFieldError("client-id");
    setFieldError("client-id", c.title);
    showError("client_detail_unavailable", clientRes.requestId, "client_detail_unavailable");
    return;
  }
  const a = clientRes.body.address;
  const willCopyEmail = !!a.email;
  // UX F6: ask before overwriting typed contact values.
  const typedPhone = ($("create-phone")?.value || "").trim();
  const typedEmail = ($("create-email")?.value || "").trim();
  const typedTz = ($("create-tz")?.value || "").trim();
  const replaceWhat = willCopyEmail ? "phone, email, and time zone" : "phone and time zone";
  if ((typedPhone || typedEmail || typedTz)
      && !globalThis.confirm(`Replace the ${replaceWhat} you already entered with the client's values?`)) {
    return;
  }
  st.createClient = clientRes.body;
  await fillCreateTimeZones(a.country || "", a.time_zone || "");
  // DEC-359 / DEC-369: Copy splits stored E.164 into the two phone boxes.
  const phoneSrc = a.phone_e164 || a.phone || "";
  fillPhoneFields($("create-phone-cc"), $("create-phone"), phoneSrc);
  // UX F6: never blank a typed email when the client has none.
  let copiedEmail = false;
  if ($("create-email") && a.email) {
    $("create-email").value = a.email;
    copiedEmail = true;
  }
  let copiedTz = false;
  if ($("create-tz") && a.time_zone) {
    $("create-tz").value = a.time_zone;
    copiedTz = true;
  }
  // PO N-01 / UX F9: announce exactly which contact fields were copied this press.
  const parts = [];
  if (phoneSrc) parts.push("phone");
  if (copiedEmail) parts.push("email");
  if (copiedTz) parts.push("time zone");
  setCopyClientStatus(
    parts.length
      ? `Copied ${parts.join(", ").replace(/, ([^,]*)$/, " and $1")} from the client.`
      : "No phone, email, or time zone on the client to copy.",
  );
}

/** UX F3 / PO L2: create-page limits failure copy + retry (not "location wasn't found"). */
function showLimitsLoadError(r) {
  show($("banner-loading"), false);
  show($("form"), false);
  showError("limits_unavailable", r?.requestId, "limits_unavailable");
  body.dataset.state = "error";
  title("Create location");
  text($("bc-page"), "New location");
  let row = $("limits-retry-row");
  if (!row) {
    row = document.createElement("p");
    row.id = "limits-retry-row";
    row.className = "action-row";
    const banner = $("banner-error");
    banner?.parentElement?.insertBefore(row, banner.nextSibling);
  }
  row.replaceChildren();
  const retry = document.createElement("button");
  retry.type = "button";
  retry.className = "button button--secondary";
  retry.id = "limits-retry";
  retry.dataset.testid = "limits-retry";
  retry.textContent = "Try again";
  retry.addEventListener("click", () => { void openCreateForm(); });
  const back = document.createElement("button");
  back.type = "button";
  back.className = "button button--secondary";
  back.id = "limits-back";
  back.textContent = "Go back";
  back.addEventListener("click", () => {
    if (history.length > 1) history.back();
    else location.assign(location.pathname.replace(/\/locations\/new\/?$/, "") || "/");
  });
  row.append(retry, document.createTextNode(" "), back);
  show(row, true);
}

/** R4C-M1: only network / 5xx / 404 use the limits retry screen. */
function limitsRetryable(lr) {
  return lr.status === null || lr.status === 404 || (Number.isInteger(lr.status) && lr.status >= 500);
}
/** R4C-M1: 401 / 403 keep the session / permission page (as at e74110a2). */
function limitsAccessDenied(lr) {
  return lr.status === 401 || lr.status === 403;
}
function limitsBlocksCreate(lr, lo) {
  return limitsAccessDenied(lr) || limitsRetryable(lr) || lo.kind === "error" || lo.kind === "error401";
}
function handleLimitsBlock(lr, lo) {
  show($("banner-loading"), false);
  show($("form"), false);
  if (limitsAccessDenied(lr) || (lo.kind === "error401" && !limitsRetryable(lr))) {
    // 401 → session-ended copy; 403 → forbidden / body error via applyErrors.
    // UX N2: Create location h1 + next-step link. UX N5: chip contradicts the message.
    title("Create location");
    text($("bc-page"), "New location");
    hideChip();
    showReadError(lr, lr.status === 401 || lo.kind === "error401" ? "error401" : undefined);
    showAccessNextStep(lr.status === 401 || lo.kind === "error401" ? "401" : "403");
    body.dataset.state = "error";
    show($("limits-retry-row"), false);
    return;
  }
  hideAccessNextStep();
  if (limitsRetryable(lr)) {
    showLimitsLoadError(lr);
    return;
  }
  // Redirect / non-JSON 200 etc.: page error, not the limits retry screen.
  showReadError(lr, lo.kind);
  body.dataset.state = "error";
  show($("limits-retry-row"), false);
}

async function openCreateForm() {
  show($("create-recovery"), false);
  show($("create-reported"), false);
  show($("create-recovery-note"), false);
  show($("limits-retry-row"), false);
  hideAccessNextStep();
  // UX F3 partial: drop a prior limits / access banner before (re)trying.
  hideErrors();
  st.locked = false;
  const lr = await api("GET", `/orgs/login-config/limits?partner_id=${encodeURIComponent(st.route.partnerId)}`, { timeoutMs: getTimeout() });
  const lo = limitsOutcome(lr);
  // r4b-SSE2-I6 / UX F3 / R4C-M1: never open create on a blocked limits answer.
  if (limitsBlocksCreate(lr, lo)) {
    handleLimitsBlock(lr, lo);
    return;
  }
  // F3: success after Try again — banner already cleared by hideErrors above.
  hideErrors();
  show($("limits-retry-row"), false);
  setLimits(lo.kind === "server" ? lo.limits : null);
  // UX N5: chip only after limits/access is known.
  setChip(st.kind, st.route.partnerId);
  fillForm({ provider_kind: "database", display_name: "", entra_allowed_tenant_ids: [], mfa_required: true, allow_db_fallback: false, name: "" });
  await loadCreateClients();
  setMode("create");
  // UX N4: after a successful limits retry, focus the h1 (not BODY).
  try { $("title")?.focus(); } catch { /* ignore */ }
}
$("btn-enable-create").addEventListener("click", async () => {
  if (!$("ack-missing").checked) return; // the checkbox alone, and this button without it, change nothing
  const key = pendingKey("create", st.route.partnerId);
  if (!ackClearsAttempt(pendingGet(key), shownAttemptId)) { showStaleAttempt(); return; }
  const lr = await api("GET", `/orgs/login-config/limits?partner_id=${encodeURIComponent(st.route.partnerId)}`, { timeoutMs: getTimeout() });
  const lo = limitsOutcome(lr);
  // SSE2 I6 / R4C-M1: Enable uses the same limits gate as openCreateForm.
  if (limitsBlocksCreate(lr, lo)) {
    handleLimitsBlock(lr, lo);
    return;
  }
  if (!clearMatchingAttempt(key)) return; // DEC144-ENABLE-CLEAR
  show($("create-recovery"), false);
  show($("limits-retry-row"), false);
  hideAccessNextStep();
  hideErrors();
  setLimits(lo.kind === "server" ? lo.limits : null);
  setChip(st.kind, st.route.partnerId);
  fillForm({ provider_kind: "database", display_name: "", entra_allowed_tenant_ids: [], mfa_required: true, allow_db_fallback: false, name: "" });
  await loadCreateClients();
  setMode("create");
  try { $("title")?.focus(); } catch { /* ignore */ }
});
$("btn-found").addEventListener("click", () => {
  const key = pendingKey("create", st.route.partnerId);
  if (!clearMatchingAttempt(key)) return;
  st.locked = true;
  show($("create-recovery"), false);
  show($("form"), false);
  show($("banner-error"), false);
  const c = FETCH_COPY.create_reported_found;
  text($("create-reported-h"), c.title);
  text($("create-reported-text"), c.text);
  show($("create-reported"), true);
  body.dataset.state = "reported";
});
if ($("client-id")) $("client-id").addEventListener("change", () => { void onCreateClientChange(); });
if ($("btn-copy-client")) $("btn-copy-client").addEventListener("click", () => { void copyContactFromClient(); });
if ($("clients-retry")) $("clients-retry").addEventListener("click", async () => {
  clearFieldError("client-id");
  show($("banner-error"), false);
  const loadErr = $("clients-load-error");
  if (loadErr) show(loadErr, false);
  await loadCreateClients();
  // Match shell F4: after retry, keep focus on the picker.
  try { $("client-id")?.focus(); } catch { /* ignore */ }
});
// SSE2 L4 / DEC-392: paste normalize matches server per field.
// display_name / reason: LoginConfigInput trim only (no collapse) — see LoginConfigInput.cs:92 / :139.
for (const id of ["lname", "tenant", "create-line1", "create-line2", "create-city"]) {
  bindTrimBeforeMaxlength($(id), "collapse");
}
bindTrimBeforeMaxlength($("dname"), "trim");
bindTrimBeforeMaxlength($("reason"), "trim");
bindTrimBeforeMaxlength($("create-postal"), "postal");
bindTrimBeforeMaxlength($("create-phone-cc"), "phone");
bindTrimBeforeMaxlength($("create-phone"), "phone");
bindTrimBeforeMaxlength($("create-email"), "trim");
// r4b-B5: '+' typed/pasted into the national box routes through the code box.
const createPhoneNational = $("create-phone");
if (createPhoneNational) {
  createPhoneNational.addEventListener("input", () => absorbLeadingPlusFromNational($("create-phone-cc"), createPhoneNational));
  createPhoneNational.addEventListener("paste", () => {
    requestAnimationFrame(() => absorbLeadingPlusFromNational($("create-phone-cc"), createPhoneNational));
  });
}
/** UX F6: append a Try again button next to a lookup field error. */
function ensureLookupRetry(fieldId, retryFn) {
  const err = $(errIdFor(fieldId));
  if (!err) return;
  const id = fieldId + "-retry";
  let btn = $(id);
  if (!btn) {
    btn = document.createElement("button");
    btn.type = "button";
    btn.className = "button button--secondary";
    btn.id = id;
    btn.dataset.testid = id;
    btn.textContent = "Try again";
    err.append(document.createTextNode(" "), btn);
  }
  btn.onclick = async () => {
    clearFieldError(fieldId);
    await retryFn();
    // UX N3: after a successful retry the button is gone — focus the field, not BODY.
    try { $(fieldId)?.focus(); } catch { /* ignore */ }
  };
}

const createPhoneCc = $("create-phone-cc");
if (createPhoneCc) {
  createPhoneCc.addEventListener("input", () => {
    const raw = createPhoneCc.value;
    let next = "";
    for (const ch of raw) {
      if (ch === "+") { if (!next.includes("+")) next += "+"; }
      else if (ch >= "0" && ch <= "9") next += ch;
    }
    if (next !== raw) createPhoneCc.value = next;
    // UX F7: lone "+" (first key of any code) is incomplete, not an error.
    // After sanitize, only a non +/digits shape would be invalid (should not happen).
    const invalid = next.length > 0 && !/^\+\d*$/.test(next);
    if (invalid) {
      createPhoneCc.setAttribute("aria-invalid", "true");
      clearFieldError("create-phone-cc");
      setFieldError("create-phone-cc", "Use + and digits only, like +1.");
    } else {
      createPhoneCc.removeAttribute("aria-invalid");
      clearFieldError("create-phone-cc");
    }
  });
}
function renderHistoryError() { show($("history-error"), st.historyError); }
function afterSaved() {
  renderHistoryError();
  renderCurrent(st.view, true);
  if (st.kind === "super") renderConnection(st.view);
  setMode("saved");
  text($("saved-loc"), st.view.name);
  show($("banner-saved"), true);
  $("banner-saved").focus();
}
$("btn-change").addEventListener("click", () => { hideErrors(); fillForm(st.view); setMode("edit"); $("m-db").checked ? $("m-db").focus() : $("m-entra").focus(); });
$("btn-cancel").addEventListener("click", () => {
  hideErrors();
  if (st.mode === "create") { if (history.length > 1) history.back(); else { $("form").reset(); syncForm(); } return; }
  show($("banner-downgrade"), false);
  setMode("view");
});
$("conflict-reload").addEventListener("click", (e) => { e.preventDefault(); location.reload(); });
// [TLD 15:08 item 5] retry the history GET only; never a write.
$("history-retry").addEventListener("click", async () => {
  const { ho } = await loadHistory();
  st.historyError = ho.kind !== "ok";
  renderHistoryError();
  setMode(st.mode);
});

// [TLD 2026-11-05 16:00] a back-forward restore never reuses an old snapshot / form: reload, so the page's fresh no-store GET
// (+ ETag) is the only way to an enabled form, and the Create guard is re-read.
addEventListener("pageshow", (e) => { if (e.persisted) location.reload(); });

// ---------- load ----------
// [TLD 2026-11-05 07:54] the history GET is bounded and never follows a redirect, like the location GET (api()).
// historyOutcome: a timeout, 3xx / followed redirect or non-JSON 200 is "unavailable" (the softer history copy on load).
async function loadHistory() {
  const h = await api("GET", `/orgs/locations/${encodeURIComponent(st.route.locationId)}/login-config/changes`, { timeoutMs: getTimeout() });
  const ho = historyOutcome(h);
  st.history = ho.kind === "ok" ? ho.items : null;
  if (st.history) renderHistory(st.history); else $("history-rows").replaceChildren();
  return { h, ho };
}
async function fillPartnerBreadcrumb(partnerId) {
  // UX F14 / N15 / PO N-03: never put the raw partner id in the crumb text.
  // Show the neutral "Partner" first (LA gets 403 on GET partners by design —
  // MayManageLocations; LoginConfigApi GetOrgPartnerAsync). Keep the id only in
  // the title tooltip for support. Swap in the name on a 200; any failed read
  // leaves "Partner".
  const el = $("bc-partner");
  if (!el || !partnerId) return;
  el.textContent = "Partner";
  el.title = partnerId;
  try {
    const r = await api("GET", `/orgs/partners/${encodeURIComponent(partnerId)}`, { timeoutMs: getTimeout() });
    if (r.status === 200 && r.body?.name) {
      el.textContent = r.body.name;
      el.title = `${r.body.name} (${partnerId})`;
    }
  } catch { /* leave "Partner"; id stays in title */ }
}

async function start() {
  st.route = parseRoute(location.pathname);
  if (!st.route) { show($("banner-loading"), false); showError("not_found", null, "route"); return; }
  await fillPartnerBreadcrumb(st.route.partnerId);
  if (st.route.mode === "create") {
    st.kind = createKind(body.dataset.adminType);
    // UX N5: do not setChip until limits/access is known (openCreateForm / Enable).
    hideChip();
    text($("bc-page"), "New location");
    // [DEC-144] a pending attempt stays blocked across reload and re-authentication. The host's data-admin-type is not
    // the acknowledgement authority; enterCreateBlocked reads reason-bounds and keeps the guard unless bounds_editor
    // is true for this partner.
    if (classifyCreateGuard(pendingGet(pendingKey("create", st.route.partnerId))).present) { await enterCreateBlocked(); return; }
    // DEC-107 [TLD 2026-11-04 16:32 Q2]: no location yet, so the reason bounds come from the limits endpoint.
    // [TLD 2026-11-04 17:28] a failed fetch or missing / invalid values -> the server's hard bounds 10 / 500 (REASON_BOUNDS);
    // a 401 / 403 is an access answer, not a limits value, so it is still shown as the page error.
    // [TLD 2026-11-04 18:35] a redirect or a 3xx is a page error and not a fallback; a non-JSON 200 is a page error.
    // Neither is a verified 401. The GET is aborted after
    // LIMITS_TIMEOUT_MS (10 s) and then falls back like a failed fetch (limitsOutcome, limitsTimeout in llc-core.mjs).
    // v1.1 Slice A [TLD 08:00 Q3]: the URL partner's bounds (its partner_reason_bounds row, else the deployment config).
    await openCreateForm();
    return;
  }
  // [TLD 2026-11-04 21:11 Q2 / Q3] redirect: "manual" + the same abort as the limits GET. A redirect is the generic
  // page error, not a verified 401. A timeout is the network page error. Neither opens a form.
  const r = await api("GET", `/orgs/locations/${encodeURIComponent(st.route.locationId)}/login-config`, { timeoutMs: getTimeout() });
  const ro = locationOutcome(r);
  if (ro.kind !== "ok") { show($("banner-loading"), false); showReadError(r, ro.kind); body.dataset.state = "error"; return; }
  st.view = r.body; st.ifMatch = ifMatchFrom(r.etag, r.body.row_version);
  // DEC-107: the GET carries the reason bounds in effect; a PUT 200 body does not, so st.limits outlives st.view.
  setLimits(limitsFrom(r.body)); // [TLD 2026-11-04 17:28] missing / invalid -> REASON_BOUNDS (D-108 copy, TLD 18:35)
  // Only a Super Admin or own-partner Partner Admin may read history (C2). The super view is recognised by its `secret` key;
  // a restricted view asks /changes: 200 = Partner Admin, 403 = org:V reader (history hidden, no form).
  const { h, ho } = await loadHistory();
  // [TLD 2026-11-05 07:54] history unavailable (timeout / redirect / non-JSON 200): the viewer kind can't be told (C2), so the
  // page error, with the softer history copy "Couldn't load history — try again" (brief item 2), not the session copy.
  const savedLanding = location.hash === "#saved";
  if (ho.kind === "unavailable" && !savedLanding) { show($("banner-loading"), false); showError("history_unavailable", h.requestId, "history_unavailable"); body.dataset.state = "error"; return; }
  // [TLD 15:08 item 5] after a confirmed create (201 -> #saved) a failed history GET keeps the saved state: the viewer is the
  // admin who just created it (super view = `secret` key, else Partner Admin; the API still decides every later write).
  st.kind = ho.kind === "unavailable" ? (viewerKind(st.view, null) === "super" ? "super" : "partner") : viewerKind(st.view, h.status);
  st.historyError = savedLanding && ho.kind !== "ok";
  if (st.kind === "unknown" || (st.kind === "super" && h.status !== 200)) { show($("banner-loading"), false); applyErrors(h); body.dataset.state = "error"; return; }
  if (st.route.partnerId !== st.view.partner_id) { show($("banner-loading"), false); showError("not_found", r.requestId, "partner_mismatch"); body.dataset.state = "error"; return; }
  setChip(st.kind, st.view.partner_id);
  const bl = $("bc-location"); text(bl, st.view.name); show(bl, true);
  renderCurrent(st.view, false);
  if (st.kind === "super") renderConnection(st.view);
  if (location.hash === "#saved") { history.replaceState(null, "", location.pathname + location.search); afterSaved(); return; }
  setMode("view"); // [TLD 15:08 item 4] Edit reconciliation: this fresh GET is on screen before any deliberate Change
}
start();
