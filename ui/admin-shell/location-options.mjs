// Location Options screen (design doc v1.4 section 11). Route #/locations/{id}/options.
// Per-location settings kept for the later transaction and fee screens (DEC-719).
// DEC-720: Super Admin and Partner Admin edit; Client Admin and Supervisor view only. The server
// decides (can_edit in the GET, and every PUT); this page only reflects it.
// The validation URL's credentials field is not built yet (waits for the DEC-722 mechanism).
// Client checks mirror LoginConfigApi.LocationOptions.cs; the server is authoritative.
import { buildLocationSignIn } from "./sign-in-rules.mjs";

/** The eleven on/off settings, grouped as on the screen. All start off. */
export const OPTION_FLAGS = [
  ["tier_based_fee_check", "Tier-based fee for check", "fees"],
  ["tier_based_fee_credit", "Tier-based fee for credit", "fees"],
  ["tier_based_fee_debit", "Tier-based fee for debit", "fees"],
  ["enable_dynamic_pricing", "Enable dynamic pricing", "fees"],
  ["print_accounting_receipt_ccca", "Print accounting receipt for CCCA", "printing"],
  ["print_merchant_copy_check", "Print merchant copy: check", "printing"],
  ["print_merchant_copy_ccca", "Print merchant copy: CCCA", "printing"],
  ["print_decline_receipt_check", "Print decline receipt for check", "printing"],
  ["print_decline_receipt_ccca", "Print decline receipt for CCCA", "printing"],
  ["allow_player_card_track", "Allow player card track", "player"],
  ["allow_player_card_id", "Allow player card ID", "player"],
];

/** Text settings: [key, label, control id]. */
const TEXT_FIELDS = [
  ["player_validation_url", "Player validation URL", "lo-url"],
  ["beginning_receipt_number", "Beginning receipt number", "lo-receipt"],
  ["gaming_day_start", "Gaming day start", "lo-gaming-day"],
  ["refund_hours", "Refund hours", "lo-refund"],
  ["maximum_transaction_amount", "Maximum transaction amount", "lo-max"],
  ["mtl_threshold_amount", "MTL threshold amount", "lo-mtl"],
  ["customer_age_limit", "Customer age limit", "lo-age"],
];

export const OPTION_LABELS = Object.fromEntries([
  ...TEXT_FIELDS.map(([k, label]) => [k, label]),
  ...OPTION_FLAGS.map(([k, label]) => [k, label]),
]);

const MSG = {
  url: "Enter a web address that starts with http:// or https://.",
  urlLong: "Player validation URL must be 500 characters or fewer.",
  urlUser: "The web address can't include a user name or password.",
  receipt: "Enter a beginning receipt number from 1 to 9999.",
  dayMissing: "Enter a gaming day start time.",
  day: "Enter the gaming day start as HH:MM on the 24-hour clock, like 04:00.",
  mtl: "Enter an MTL threshold amount from 1 to 99999.",
  age: "Enter a customer age limit from 18 to 99.",
  refund: "Enter refund hours from 1 to 99, or leave it blank.",
  max: "Enter a maximum transaction amount from 1 to 999999.",
};

function wholeNumber(text, min, max) {
  const t = String(text ?? "").trim();
  // Digits only, and no leading zeros (0100 is refused, not read as 100).
  if (!/^(0|[1-9][0-9]*)$/.test(t)) return null;
  const n = Number(t);
  return Number.isSafeInteger(n) && n >= min && n <= max ? n : null;
}

/**
 * Turns what was typed into the PUT body, or the field errors that stop it.
 * @param {Record<string, string|boolean>} raw text boxes as typed, checkboxes as booleans
 * @returns {{ body: Record<string, any> | null, fields: {field: string, code: string}[] }}
 */
export function readLocationOptions(raw) {
  const fields = [];
  const body = {};

  const url = String(raw.player_validation_url ?? "").trim();
  if (!url) body.player_validation_url = null;
  else if ([...url].length > 500) fields.push({ field: "player_validation_url", code: MSG.urlLong });
  else {
    let parsed = null;
    try { parsed = /\s/.test(url) ? null : new URL(url); } catch { parsed = null; }
    if (!parsed || !/^https?:\/\//i.test(url) || !parsed.hostname) fields.push({ field: "player_validation_url", code: MSG.url });
    else if (parsed.username || parsed.password) fields.push({ field: "player_validation_url", code: MSG.urlUser });
    else body.player_validation_url = url;
  }

  const num = (key, min, max, message, optional) => {
    const text = String(raw[key] ?? "").trim();
    if (!text && optional) { body[key] = null; return; }
    const n = wholeNumber(text, min, max);
    if (n === null) fields.push({ field: key, code: message });
    else body[key] = n;
  };
  num("beginning_receipt_number", 1, 9999, MSG.receipt, false);

  const day = String(raw.gaming_day_start ?? "").trim();
  if (!day) fields.push({ field: "gaming_day_start", code: MSG.dayMissing });
  else if (!/^([01][0-9]|2[0-3]):[0-5][0-9]$/.test(day)) fields.push({ field: "gaming_day_start", code: MSG.day });
  else body.gaming_day_start = day;

  num("mtl_threshold_amount", 1, 99999, MSG.mtl, false);
  num("customer_age_limit", 18, 99, MSG.age, false);
  num("refund_hours", 1, 99, MSG.refund, true);
  num("maximum_transaction_amount", 1, 999999, MSG.max, false);

  for (const [key] of OPTION_FLAGS) body[key] = raw[key] === true;
  return fields.length ? { body: null, fields } : { body, fields };
}

function h(tag, props, text) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v == null || v === false) continue;
    if (k === "className") node.className = v;
    else if (k === "htmlFor") node.htmlFor = v;
    else if (k in node && k !== "list") node[k] = v;
    else node.setAttribute(k, v === true ? "" : String(v));
  }
  if (text !== undefined) node.textContent = text;
  return node;
}

function banner(kind, title, text, id) {
  const b = h("div", { className: "banner banner--" + kind, role: kind === "error" ? "alert" : "status", id });
  b.append(h("span", {}, title));
  if (text) b.append(h("p", {}, text));
  return b;
}

function controlId(field) {
  const hit = TEXT_FIELDS.find(([k]) => k === field);
  return hit ? hit[2] : "lo-" + String(field).replace(/_/g, "-");
}

function clearErrors(form) {
  form.querySelector(".error-summary")?.remove();
  for (const f of form.querySelectorAll(".field.has-error")) f.classList.remove("has-error");
  for (const e of form.querySelectorAll(".error-text")) e.remove();
  for (const c of form.querySelectorAll("[aria-invalid]")) c.removeAttribute("aria-invalid");
}

function renderErrors(form, fields) {
  clearErrors(form);
  const list = (Array.isArray(fields) ? fields : []).filter((f) => f && f.code);
  if (!list.length) return;
  const summary = h("div", { className: "error-summary", role: "alert", id: "error-summary" });
  summary.append(h("h2", {}, "There is a problem"));
  const ul = h("ul");
  for (const item of list) {
    const id = controlId(item.field);
    const control = form.querySelector("#" + id);
    const li = h("li");
    li.append(h("a", { href: control ? "#" + id : "#error-summary" }, item.code));
    ul.append(li);
    if (!control) continue;
    control.setAttribute("aria-invalid", "true");
    const fieldEl = control.closest(".field");
    if (!fieldEl) continue;
    fieldEl.classList.add("has-error");
    fieldEl.append(h("p", { className: "error-text", id: id + "-error" }, item.code));
  }
  summary.append(ul);
  form.prepend(summary);
}

function showValue(key, value) {
  if (value === null || value === undefined || value === "") return "(blank)";
  if (typeof value === "boolean") return value ? "On" : "Off";
  if (key === "maximum_transaction_amount" || key === "mtl_threshold_amount") return "$" + value;
  return String(value);
}

function historyTable(items) {
  const table = h("table", { className: "data lo-history__table" });
  const head = h("tr");
  for (const name of ["When", "Changed by", "What changed"]) head.append(h("th", { scope: "col" }, name));
  const thead = h("thead");
  thead.append(head);
  const tbody = h("tbody");
  for (const ch of items) {
    const tr = h("tr");
    const what = h("td");
    if (ch.change_kind === "create") {
      what.append(h("div", {}, "Options saved for the first time."));
    }
    // Listed in the order of the form (OPTION_LABELS), whatever order the server sent.
    const named = ch.change_kind === "create" ? Object.keys(ch.after || {}) : (ch.changed_fields || []);
    const fields = Object.keys(OPTION_LABELS).filter((k) => named.includes(k)).concat(named.filter((k) => !OPTION_LABELS[k] && ch.change_kind !== "create"));
    for (const key of fields) {
      const label = OPTION_LABELS[key] || key;
      const after = showValue(key, ch.after?.[key]);
      const line = ch.change_kind === "create"
        ? `${label}: ${after}`
        : `${label}: ${showValue(key, ch.before?.[key])} → ${after}`;
      what.append(h("div", {}, line));
    }
    tr.append(
      h("td", {}, String(ch.at || "").replace("T", " ").replace(/\.\d+Z$/, " UTC").replace(/Z$/, " UTC")),
      // The sign-in user name recorded with the change; older rows have none and show the user id.
      h("td", {}, ch.actor_name || ch.actor_user_id || ""),
      what,
    );
    tbody.append(tr);
  }
  table.append(thead, tbody);
  return table;
}

/**
 * @param {{
 *   main: HTMLElement,
 *   api: (path: string, opts?: any) => Promise<{status: number, body?: any}>,
 *   id: string,
 *   denied: () => void,
 *   setCrumbs?: (parts: {label: string, href?: string}[]) => void,
 *   setViewOnlyChrome?: (on: boolean) => void,
 *   role?: string,
 * }} ctx
 */
export async function showLocationOptions(ctx) {
  const { main, api, id, denied, setCrumbs } = ctx;
  const base = "/api/orgs/locations/" + encodeURIComponent(id) + "/options";
  const got = await api(base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200) {
    main.replaceChildren(h("h1", {}, "Not found"), h("p", {}, "That record is not available."));
    return;
  }
  let state = got.body;
  const canEdit = state.can_edit === true;
  ctx.setViewOnlyChrome?.(!canEdit);
  setCrumbs?.([
    { label: "Locations", href: "#/locations" },
    { label: state.name || "Location", href: "#/locations/" + id },
    { label: "Options" },
  ]);

  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, "Location options"));
  pageHead.append(h("p", { className: "page-lead" }, [state.name, state.client_name].filter(Boolean).join(" · ")));
  // Drawn in one go at the end: the sign-in section is read first, and a second draw of the
  // route in the meantime must not leave two forms on the page.
  const top = [pageHead];

  if (!canEdit) {
    const editor = ctx.role === "Super Admin" || ctx.role === "Partner Admin";
    const why = state.status === "inactive" && editor
      ? "This location is inactive, so its options can't be changed."
      : "You can view this setting but not change it.";
    top.push(banner("info", why, "", "banner-view-only"));
  } else if (!state.saved) {
    top.push(banner("info", "No options saved yet", "These are the starting values. Enter a gaming day start, then save.", "banner-not-saved"));
  }

  const form = h("form", { className: "card partner-form location-options-form", noValidate: true });
  const controls = {};

  function section(titleId, title) {
    const sec = h("section", { className: "section", "aria-labelledby": titleId });
    sec.append(h("h2", { className: "section-title", id: titleId }, title));
    const grid = h("div", { className: "grid" });
    sec.append(grid);
    form.append(sec);
    return grid;
  }

  function textField(grid, key, span, attrs, hint, optional) {
    const [, label, cid] = TEXT_FIELDS.find(([k]) => k === key);
    const field = h("div", { className: "field span-" + span });
    const lab = h("label", { htmlFor: cid }, label);
    if (optional) {
      lab.append(document.createTextNode(" "));
      lab.append(h("span", { className: "optional" }, "(optional)"));
    }
    const input = h("input", { id: cid, name: key, type: "text", className: "field__input", autocomplete: "off", ...attrs });
    const value = state.options?.[key];
    input.value = value === null || value === undefined ? "" : String(value);
    input.disabled = !canEdit;
    field.append(lab, input);
    if (hint) {
      const hintId = cid + "-hint";
      field.append(h("p", { className: "hint", id: hintId }, hint));
      input.setAttribute("aria-describedby", hintId);
    }
    grid.append(field);
    controls[key] = input;
  }

  function checks(grid, group, note) {
    const box = h("div", { className: "lo-checks" });
    for (const [key, label, g] of OPTION_FLAGS) {
      if (g !== group) continue;
      const cid = controlId(key);
      const lab = h("label", { className: "lo-check", htmlFor: cid });
      const cb = h("input", { id: cid, name: key, type: "checkbox" });
      cb.checked = state.options?.[key] === true;
      cb.disabled = !canEdit;
      lab.append(cb, h("span", {}, label));
      box.append(lab);
      controls[key] = cb;
    }
    grid.append(box);
    if (note) grid.append(h("p", { className: "hint lo-note" }, note));
  }

  const gValidation = section("lo-sec-validation", "Player validation");
  textField(gValidation, "player_validation_url", 8, { maxLength: 500, inputMode: "url", placeholder: "https://cms.example.com/players/validate" },
    "Leave blank for no patron lookup.", true);

  const gReceipts = section("lo-sec-receipts", "Receipts and gaming day");
  textField(gReceipts, "beginning_receipt_number", 3, { maxLength: 4, inputMode: "numeric" }, "1 to 9999. Resets to this each year.");
  textField(gReceipts, "gaming_day_start", 3, { maxLength: 5, placeholder: "04:00" }, "24-hour clock, HH:MM.");
  textField(gReceipts, "refund_hours", 2, { maxLength: 2, inputMode: "numeric" }, "1 to 99, from the transaction time.", true);

  const gLimits = section("lo-sec-limits", "Limits");
  textField(gLimits, "maximum_transaction_amount", 3, { maxLength: 6, inputMode: "numeric" }, "Whole dollars, fee excluded.");
  textField(gLimits, "mtl_threshold_amount", 3, { maxLength: 5, inputMode: "numeric" }, "Whole dollars, 1 to 99999.");
  textField(gLimits, "customer_age_limit", 2, { maxLength: 2, inputMode: "numeric" }, "18 to 99.");

  checks(section("lo-sec-fees", "Fees"), "fees", "When a tier-based fee is off, the General fee applies.");
  checks(section("lo-sec-printing", "Printing"), "printing", "CCCA covers credit and debit.");
  checks(section("lo-sec-player", "Player card"), "player", "Each setting controls whether that field is shown.");

  // How the location's people sign in: its own section and API, saved by the same Save button.
  const signIn = await buildLocationSignIn({ api, id, form });

  const actions = h("div", { className: "actions" });
  let submit = null;
  if (canEdit) {
    submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    submit.append(h("span", { className: "btn-primary__press" }, "Save"));
    actions.append(submit);
  }
  const back = h("a", { className: "button button--secondary btn-secondary", href: "#/locations/" + id }, canEdit ? "Cancel" : "Back to location");
  actions.append(back);
  form.append(actions);

  function typed() {
    const raw = {};
    for (const [key] of TEXT_FIELDS) raw[key] = controls[key].value;
    for (const [key] of OPTION_FLAGS) raw[key] = controls[key].checked === true;
    return raw;
  }
  let loaded = JSON.stringify(typed());

  function note(kind, title, text) {
    main.querySelector("#lo-result")?.remove();
    main.querySelector("#banner-not-saved")?.remove();
    form.before(banner(kind, title, text, "lo-result"));
  }

  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    if (!canEdit) return;
    clearErrors(form);
    main.querySelector("#lo-result")?.remove();
    // One Save for both parts. A part that was not touched is not sent, except that the options
    // are sent when nothing was touched at all, as before.
    const signInDirty = signIn?.dirty() === true;
    const optionsDirty = JSON.stringify(typed()) !== loaded || !signInDirty;
    let optionsBody = null;
    if (optionsDirty) {
      const read = readLocationOptions(typed());
      if (!read.body) return renderErrors(form, read.fields);
      optionsBody = read.body;
    }
    let signInBody = null;
    if (signInDirty) {
      signInBody = signIn.read();
      if (!signInBody) return;
    }
    const name = state.name || "this location";
    submit.disabled = true;
    let optionsSaved = false;
    if (optionsBody) {
      let res;
      try {
        res = await api(base, {
          method: "PUT",
          headers: { "content-type": "application/json", "if-match": '"' + String(state.row_version ?? 0) + '"' },
          body: JSON.stringify(optionsBody),
          signal: AbortSignal.timeout(12000),
        });
      } catch {
        submit.disabled = false;
        return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
      }
      if (res.status !== 200) submit.disabled = false;
      if (res.status === 401) return;
      if (res.status === 403) return denied();
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        return renderErrors(form, res.body.fields);
      }
      if (res.status === 409 && res.body?.error === "concurrency_conflict") {
        return note("error", "Not saved", "Someone else changed these options while you were editing. Reload the page to see their changes, then try again.");
      }
      if (res.status === 409 && res.body?.error === "org_inactive") {
        return note("error", "Not saved", "This location is inactive, so its options can't be changed.");
      }
      if (res.status !== 200) return note("error", "Could not save the options", "The server refused the request.");
      state = res.body;
      for (const [key] of TEXT_FIELDS) {
        const v = state.options?.[key];
        controls[key].value = v === null || v === undefined ? "" : String(v);
      }
      for (const [key] of OPTION_FLAGS) controls[key].checked = state.options?.[key] === true;
      loaded = JSON.stringify(typed());
      history.hidden = true;
      history.replaceChildren();
      optionsSaved = true;
    }
    if (signInBody) {
      const done = await signIn.save(signInBody);
      submit.disabled = false;
      if (done.status === 401) return;
      if (done.status === 403) return denied();
      if (!done.ok) {
        const also = optionsSaved ? "The other options were saved. " : "";
        // A field error is already shown beside the field.
        return note("error", optionsSaved ? "Sign-in settings not saved" : "Not saved", also + (done.text || "Check the sign-in settings and save again."));
      }
    }
    submit.disabled = false;
    return note("info", "Saved", "Location options for " + name + " were saved.");
  });

  const history = h("div", { className: "lo-history", id: "lo-history", hidden: true });
  const historyLink = h("button", { type: "button", className: "button button--secondary btn-secondary lo-history__toggle" }, "View change history");
  historyLink.addEventListener("click", async () => {
    if (!history.hidden) { history.hidden = true; return; }
    const res = await api(base + "/changes");
    if (res.status === 401) return;
    history.replaceChildren(h("h2", { className: "lo-history__title" }, "Change history"));
    if (res.status !== 200) history.append(h("p", {}, "The change history could not be loaded."));
    else if (!(res.body?.items || []).length) history.append(h("p", {}, "No changes yet."));
    else history.append(historyTable(res.body.items));
    history.hidden = false;
  });

  main.replaceChildren(...top, form, historyLink, history, ...(signIn ? signIn.history : []));
}
