// Fee configuration (owner request 2026-12-02): two screens that belong to one location.
//   #/locations/{id}/player-tiers   the location's player tiers: add box on top, grid below
//   #/locations/{id}/fees           the location's fees: add box on top, grid below
// Who may change them is the Fees row in Roles & permissions: Edit adds and deactivates, Delete deletes.
// The server decides (can_edit and can_delete in each GET, and every write); these pages only reflect it.
// Nothing is removed from the database: a tier is deactivated; a fee is deactivated or deleted, and a
// deleted fee is kept by the server and only hidden.
// Client checks mirror LoginConfigApi.FeeConfiguration.cs; the server is authoritative.
import { pageKit } from "./master-table.mjs";

const { h, banner, clearErrors, renderErrors, statusBadge } = pageKit;

const TIER_MSG = {
  name: "Enter a tier name.",
  nameLong: "Tier name must be 100 characters or fewer.",
  code: "Lookup code can use letters, numbers, hyphens and underscores, up to 20 characters.",
};

/**
 * Turns what was typed for a tier into the request body, or the field errors that stop it.
 * @param {{ name?: string, code?: string }} raw
 */
export function readPlayerTier(raw) {
  const fields = [];
  const name = String(raw.name ?? "").trim();
  if (!name) fields.push({ field: "name", code: TIER_MSG.name });
  else if ([...name].length > 100) fields.push({ field: "name", code: TIER_MSG.nameLong });
  const code = String(raw.code ?? "").trim();
  if (code && !/^[A-Za-z0-9_-]{1,20}$/.test(code)) fields.push({ field: "code", code: TIER_MSG.code });
  if (fields.length) return { body: null, fields };
  return { body: { name, code: code || null }, fields };
}

const FEE_MSG = {
  type: "Choose a transaction type.",
  from: "Enter the amount this fee starts at, such as 0 or 100.01.",
  to: "Enter the amount this fee ends at, or leave it blank for no upper limit.",
  toLow: "Amount to must be the same as or more than amount from.",
  base: "Enter the base fee as an amount, such as 5.00.",
  percent: "Enter the fee percentage as a number from 0 to 100, with up to 3 decimal places.",
  min: "Enter the minimum fee as an amount, or leave it blank.",
  max: "Enter the maximum fee as an amount, or leave it blank.",
  maxLow: "Maximum fee must be the same as or more than minimum fee.",
  effective: "Enter the date this fee takes effect.",
  past: "Effective from cannot be before today.",
};
const MONEY_RE = /^\d{1,10}(\.\d{1,2})?$/;
const PERCENT_RE = /^\d{1,3}(\.\d{1,3})?$/;

/**
 * The status a fee shows: "Inactive" when switched off, "Future" when its effective-from date is after
 * today (it waits until that day), otherwise "Active".
 */
export function feeStatus(fee, todayText) {
  if (fee?.is_active !== true) return "Inactive";
  return typeof fee.effective_from === "string" && fee.effective_from > todayText ? "Future" : "Active";
}

/**
 * True when a newer fee has taken the place of this one: another active fee for the same transaction
 * type, tier and terminal type whose amount range overlaps this one's, with a later effective-from date
 * that has arrived (not after today). A fee still waiting as Future replaces nothing yet.
 */
export function replacedByNewer(fee, fees, todayText) {
  const same = (a, b) => (a ?? null) === (b ?? null);
  const top = (f) => (f.amount_to === null || f.amount_to === undefined ? Infinity : Number(f.amount_to));
  return (fees || []).some((o) => o !== fee && o.is_active === true
    && o.transaction_type_id === fee.transaction_type_id && same(o.tier_id, fee.tier_id) && same(o.terminal_type_id, fee.terminal_type_id)
    && typeof o.effective_from === "string" && o.effective_from > fee.effective_from && o.effective_from <= todayText
    && Number(o.amount_from) <= top(fee) && Number(fee.amount_from) <= top(o));
}

/** Today on this computer's calendar, as yyyy-mm-dd: what a new fee takes as its effective-from date. */
export function today(now = new Date()) {
  const two = (n) => String(n).padStart(2, "0");
  return now.getFullYear() + "-" + two(now.getMonth() + 1) + "-" + two(now.getDate());
}

function realDate(text) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(text)) return false;
  const d = new Date(text + "T00:00:00Z");
  return !Number.isNaN(d.getTime()) && d.toISOString().slice(0, 10) === text;
}

/**
 * Turns what was typed for a fee into the request body, or the field errors that stop it.
 * Amounts travel as text so no cent is lost on the way.
 * @param {Record<string, string>} raw
 */
export function readFee(raw) {
  const fields = [];
  const text = (k) => String(raw[k] ?? "").trim();
  const money = (k, required, message) => {
    const t = text(k);
    if (!t) {
      if (required) fields.push({ field: k, code: message });
      return null;
    }
    if (!MONEY_RE.test(t)) {
      fields.push({ field: k, code: message });
      return null;
    }
    return t;
  };
  const type = text("transaction_type_id");
  if (!type) fields.push({ field: "transaction_type_id", code: FEE_MSG.type });
  const from = money("amount_from", true, FEE_MSG.from);
  const to = money("amount_to", false, FEE_MSG.to);
  if (from !== null && to !== null && Number(to) < Number(from)) fields.push({ field: "amount_to", code: FEE_MSG.toLow });
  const base = money("base_fee", false, FEE_MSG.base);
  let percent = text("fee_percent") || null;
  if (percent !== null && !(PERCENT_RE.test(percent) && Number(percent) <= 100)) {
    fields.push({ field: "fee_percent", code: FEE_MSG.percent });
    percent = null;
  }
  const min = money("min_fee", false, FEE_MSG.min);
  const max = money("max_fee", false, FEE_MSG.max);
  if (min !== null && max !== null && Number(max) < Number(min)) fields.push({ field: "max_fee", code: FEE_MSG.maxLow });
  const effective = text("effective_from");
  if (!realDate(effective)) fields.push({ field: "effective_from", code: FEE_MSG.effective });
  if (fields.length) return { body: null, fields };
  return {
    body: {
      transaction_type_id: type,
      tier_id: text("tier_id") || null,
      terminal_type_id: text("terminal_type_id") || null,
      amount_from: from,
      amount_to: to,
      // A blank base fee or percentage is zero: a fee may be base only, percentage only, or both.
      base_fee: base ?? "0",
      fee_percent: percent ?? "0",
      min_fee: min,
      max_fee: max,
      effective_from: effective,
    },
    fields,
  };
}

/** 1234.5 -> "1,234.50" */
export function money(value) {
  const n = Number(value);
  if (value === null || value === undefined || value === "" || Number.isNaN(n)) return "";
  const [whole, cents] = n.toFixed(2).split(".");
  return whole.replace(/\B(?=(\d{3})+(?!\d))/g, ",") + "." + cents;
}

/** 2.5 -> "2.5%", 2 -> "2%" */
export function percent(value) {
  const n = Number(value);
  if (value === null || value === undefined || value === "" || Number.isNaN(n)) return "";
  return String(Number(n.toFixed(3))) + "%";
}

/** The amount range of a fee, in words. */
export function amountRange(fee) {
  return fee.amount_to === null || fee.amount_to === undefined
    ? money(fee.amount_from) + " and above"
    : money(fee.amount_from) + " to " + money(fee.amount_to);
}

/** The fee of a row, in words: "5.00 + 3%", "3%" when there is no base fee, "5.00" when there is no percentage. */
export function feeWords(fee) {
  const base = Number(fee.base_fee) || 0;
  const pct = Number(fee.fee_percent) || 0;
  if (base > 0 && pct > 0) return money(base) + " + " + percent(pct);
  return pct > 0 ? percent(pct) : money(base);
}

function notFound(main) {
  main.replaceChildren(h("h1", {}, "Not found"), h("p", {}, "That record is not available."));
}

function head(main, ctx, state, title, lead) {
  ctx.setCrumbs?.([
    { label: "Locations", href: "#/locations" },
    { label: state.name || "Location", href: "#/locations/" + ctx.id },
    { label: title },
  ]);
  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, title));
  pageHead.append(h("p", { className: "page-lead" }, [state.name, state.client_name].filter(Boolean).join(" · ")));
  main.replaceChildren(pageHead);
  if (lead) main.append(h("p", { className: "fc-lead" }, lead));
  if (state.can_edit !== true) {
    const why = state.status === "inactive"
      ? "This location is inactive, so this can't be changed."
      : "You can view this but not change it.";
    main.append(banner("info", why, "", "banner-view-only"));
  }
}

function refusedText(res, what) {
  if (res.status === 404) return "That " + what + " is no longer in the list. Reload the page.";
  if (res.status === 409 && res.body?.error === "concurrency_conflict") {
    return "Someone else changed this " + what + " while you were working. Reload the page to see their change, then try again.";
  }
  if (res.status === 409 && res.body?.error === "org_inactive") return "This location is inactive, so this can't be changed.";
  return "The server refused the request.";
}

/**
 * A location's player tiers: #/locations/{id}/player-tiers.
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
export async function showPlayerTiers(ctx) {
  const { main, api, id, denied } = ctx;
  const base = "/api/orgs/locations/" + encodeURIComponent(id) + "/player-tiers";
  const got = await api(base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200) return notFound(main);
  let state = got.body;
  const canEdit = state.can_edit === true;
  ctx.setViewOnlyChrome?.(!canEdit);
  head(main, ctx, state, "Player tiers",
    "The tiers this location's player cards use. Fees can be set per tier. A patron with no player card pays the General fee.");

  let editing = null;
  let form = null;
  const controls = {};
  const gridHost = h("div", { className: "list-card mt-card" });

  function note(kind, title, text) {
    main.querySelector("#fc-result")?.remove();
    (form || gridHost).before(banner(kind, title, text, "fc-result"));
  }

  function setEditing(item) {
    editing = item;
    clearErrors(form);
    controls.name.value = item ? item.name || "" : "";
    controls.code.value = item ? item.code || "" : "";
    controls.title.textContent = item ? "Change tier" : "Add a tier";
    controls.submitText.textContent = item ? "Save changes" : "Add";
    controls.cancel.hidden = !item;
  }

  if (canEdit) {
    form = h("form", { className: "card partner-form master-form", noValidate: true });
    const sec = h("section", { className: "section", "aria-labelledby": "pt-form-title" });
    controls.title = h("h2", { className: "section-title", id: "pt-form-title" }, "Add a tier");
    const grid = h("div", { className: "grid" });
    const field = (key, label, span, attrs, hint) => {
      const cid = "pt-" + key;
      const wrap = h("div", { className: "field span-" + span });
      const lab = h("label", { htmlFor: cid }, label);
      if (hint) {
        lab.append(document.createTextNode(" "));
        lab.append(h("span", { className: "optional" }, hint));
      }
      const input = h("input", { id: cid, name: key, type: "text", className: "field__input", autocomplete: "off", ...attrs });
      wrap.append(lab, input);
      grid.append(wrap);
      controls[key] = input;
    };
    field("name", "Tier name", 4, { maxLength: 100 });
    field("code", "Lookup code", 4, { maxLength: 20, placeholder: "As the player card lookup returns it" }, "(optional)");
    sec.append(controls.title, grid);
    const actions = h("div", { className: "actions" });
    const submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    controls.submitText = h("span", { className: "btn-primary__press" }, "Add");
    submit.append(controls.submitText);
    controls.cancel = h("button", { type: "button", className: "button button--secondary btn-secondary", hidden: true }, "Cancel");
    controls.cancel.addEventListener("click", () => {
      main.querySelector("#fc-result")?.remove();
      setEditing(null);
    });
    actions.append(submit, controls.cancel);
    form.append(sec, actions);

    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      clearErrors(form);
      main.querySelector("#fc-result")?.remove();
      const read = readPlayerTier({ name: controls.name.value, code: controls.code.value });
      if (!read.body) return renderErrors(form, read.fields, (f) => "pt-" + f);
      const target = editing;
      submit.disabled = true;
      let res;
      try {
        res = await api(target ? base + "/" + encodeURIComponent(target.tier_id) : base, {
          method: target ? "PUT" : "POST",
          headers: target
            ? { "content-type": "application/json", "if-match": '"' + String(target.row_version) + '"' }
            : { "content-type": "application/json" },
          body: JSON.stringify(read.body),
          signal: AbortSignal.timeout(12000),
        });
      } catch {
        submit.disabled = false;
        return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
      }
      submit.disabled = false;
      if (res.status === 401) return;
      if (res.status === 403) return denied();
      if (res.status === 200 || res.status === 201) {
        state = res.body;
        setEditing(null);
        drawGrid();
        return note("info", target ? "Saved" : "Added", read.body.name + (target ? " was saved." : " was added."));
      }
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        return renderErrors(form, res.body.fields, (f) => "pt-" + f);
      }
      return note("error", target ? "Not saved" : "Not added", refusedText(res, "tier"));
    });
    main.append(form);
  }

  async function setActive(item, active) {
    main.querySelector("#fc-result")?.remove();
    let res;
    try {
      res = await api(base + "/" + encodeURIComponent(item.tier_id) + (active ? "/activate" : "/deactivate"), {
        method: "POST",
        headers: { "if-match": '"' + String(item.row_version) + '"' },
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status !== 200) return note("error", active ? "Not activated" : "Not deactivated", refusedText(res, "tier"));
    state = res.body;
    if (editing && editing.tier_id === item.tier_id) setEditing(null);
    drawGrid();
    return note("info", active ? "Activated" : "Deactivated",
      item.name + (active ? " is active again." : " is inactive. Fees already set for it stay, and it can be activated again."));
  }

  function drawGrid() {
    const items = Array.isArray(state.items) ? state.items : [];
    const table = h("table", { className: "data mt-table" });
    table.append(h("caption", { className: "sr-only" }, "Player tiers"));
    // Who changed a tier and when stays in the database; the grid does not show it.
    const cols = ["Tier name", "Lookup code", "Status"];
    if (canEdit) cols.push("Actions");
    const headRow = h("tr");
    for (const name of cols) headRow.append(h("th", { scope: "col" }, name));
    const thead = h("thead");
    thead.append(headRow);
    const tbody = h("tbody");
    // The general fee is not a row in the database; it is shown so nobody adds a tier for it.
    const general = h("tr", { className: "fc-general" });
    general.append(
      h("td", { "data-label": "Tier name" }, "General"),
      h("td", { "data-label": "Lookup code", className: "mt-changed" }, "For patrons with no player card"),
      h("td", { "data-label": "Status" }, "Always on"),
    );
    if (canEdit) general.append(h("td", { className: "mt-actions" }, ""));
    tbody.append(general);
    for (const item of items) {
      const tr = h("tr", { "data-tier-id": item.tier_id });
      const status = h("td", { "data-label": "Status" });
      status.append(statusBadge(item.is_active === true));
      tr.append(
        h("td", { "data-label": "Tier name" }, item.name || ""),
        h("td", { "data-label": "Lookup code" }, item.code || ""),
        status,
      );
      if (canEdit) {
        const td = h("td", { className: "mt-actions" });
        const edit = h("button", { type: "button", className: "mt-action", "aria-label": "Edit " + item.name }, "Edit");
        edit.addEventListener("click", () => {
          main.querySelector("#fc-result")?.remove();
          setEditing(item);
          controls.name.focus?.();
        });
        const toggle = h("button", {
          type: "button", className: "mt-action",
          "aria-label": (item.is_active ? "Deactivate " : "Activate ") + item.name,
        }, item.is_active ? "Deactivate" : "Activate");
        toggle.addEventListener("click", () => setActive(item, !item.is_active));
        td.append(edit, toggle);
        tr.append(td);
      }
      tbody.append(tr);
    }
    table.append(thead, tbody);
    gridHost.replaceChildren(table);
  }

  drawGrid();
  main.append(gridHost);
}

/**
 * A location's fees: #/locations/{id}/fees.
 * @param {Parameters<typeof showPlayerTiers>[0]} ctx
 */
export async function showFeeConfig(ctx) {
  const { main, api, id, denied } = ctx;
  const base = "/api/orgs/locations/" + encodeURIComponent(id) + "/fees";
  const got = await api(base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200) return notFound(main);
  let state = got.body;
  const canEdit = state.can_edit === true;
  const canDelete = state.can_delete === true;
  ctx.setViewOnlyChrome?.(!canEdit);
  head(main, ctx, state, "Fee configuration",
    "The fee charged for each transaction type, by player tier, terminal type and amount range. The fee is the base fee plus the percentage of the amount.");

  /** The fee whose Delete was clicked once and now waits for the second click. */
  let confirming = null;
  let form = null;
  const controls = {};
  const gridHost = h("div", { className: "list-card fc-card" });

  function note(kind, title, text) {
    main.querySelector("#fc-result")?.remove();
    (form || gridHost).before(banner(kind, title, text, "fc-result"));
  }

  /** Fills a select: the first choice, then the offered values. */
  function fillSelect(select, first, offered, idKey) {
    select.replaceChildren();
    select.append(h("option", { value: first.value }, first.label));
    for (const o of offered || []) select.append(h("option", { value: o[idKey] }, o.name));
    select.value = first.value;
  }

  // Today on the location's calendar, as the API gives it; this computer's date when it does not.
  const startDay = () => (typeof state.today === "string" && realDate(state.today) ? state.today : today());

  /** Empties the box for the next fee. A fee is never changed: a new price is a new fee from its own date. */
  function resetForm() {
    clearErrors(form);
    fillSelect(controls.transaction_type_id, { value: "", label: (state.transaction_types || []).length ? "Select…" : "None selected for this location" }, state.transaction_types, "value_id");
    fillSelect(controls.tier_id, { value: "", label: "General (no player card)" }, state.tiers, "tier_id");
    fillSelect(controls.terminal_type_id, { value: "", label: "All" }, state.terminal_types, "value_id");
    for (const k of ["amount_from", "amount_to", "base_fee", "fee_percent", "min_fee", "max_fee"]) controls[k].value = "";
    // Today, or a later day for a fee that waits as Future until then. Nothing before today can be picked.
    controls.effective_from.value = startDay();
    controls.effective_from.min = startDay();
  }

  if (canEdit) {
    form = h("form", { className: "card partner-form master-form fee-form", noValidate: true });
    const sec = h("section", { className: "section", "aria-labelledby": "fee-form-title" });
    const title = h("h2", { className: "section-title", id: "fee-form-title" }, "Add a fee");
    const grid = h("div", { className: "grid" });
    const field = (key, label, span, control, hint) => {
      const cid = "fee-" + key;
      const wrap = h("div", { className: "field span-" + span });
      const lab = h("label", { htmlFor: cid }, label);
      if (hint) {
        lab.append(document.createTextNode(" "));
        lab.append(h("span", { className: "optional" }, hint));
      }
      control.id = cid;
      control.name = key;
      wrap.append(lab, control);
      grid.append(wrap);
      controls[key] = control;
    };
    const select = () => h("select", { className: "field__input" });
    const amount = (max) => h("input", { type: "text", className: "field__input", inputMode: "decimal", autocomplete: "off", maxLength: max });
    field("transaction_type_id", "Transaction type", 3, select());
    field("tier_id", "Player tier", 3, select());
    field("terminal_type_id", "Terminal type", 2, select());
    field("amount_from", "Amount from", 2, amount(13));
    field("amount_to", "Amount to", 2, amount(13), "(optional)");
    controls.amount_to.placeholder = "No upper limit";
    field("base_fee", "Base fee", 2, amount(13));
    field("fee_percent", "Fee %", 2, amount(7));
    field("min_fee", "Minimum fee", 2, amount(13), "(optional)");
    field("max_fee", "Maximum fee", 2, amount(13), "(optional)");
    field("effective_from", "Effective from", 2, h("input", { type: "date", className: "field__input" }));
    sec.append(title, grid);
    const actions = h("div", { className: "actions" });
    const submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    submit.append(h("span", { className: "btn-primary__press" }, "Add"));
    actions.append(submit);
    form.append(sec, actions);

    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      clearErrors(form);
      main.querySelector("#fc-result")?.remove();
      const raw = {};
      for (const [k, c] of Object.entries(controls)) if (c && "value" in c && c.name === k) raw[k] = c.value;
      const read = readFee(raw);
      if (!read.body) return renderErrors(form, read.fields, (f) => "fee-" + f);
      // Not before today. The API checks it again.
      if (read.body.effective_from < startDay()) {
        return renderErrors(form, [{ field: "effective_from", code: FEE_MSG.past }], (f) => "fee-" + f);
      }
      submit.disabled = true;
      let res;
      try {
        res = await api(base, {
          method: "POST",
          headers: { "content-type": "application/json" },
          body: JSON.stringify(read.body),
          signal: AbortSignal.timeout(12000),
        });
      } catch {
        submit.disabled = false;
        return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
      }
      submit.disabled = false;
      if (res.status === 401) return;
      if (res.status === 403) return denied();
      if (res.status === 201) {
        const future = read.body.effective_from > startDay();
        state = res.body;
        resetForm();
        drawGrid();
        return note("info", "Added", future ? "The fee was added. It takes effect on " + read.body.effective_from + "." : "The fee was added.");
      }
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        return renderErrors(form, res.body.fields, (f) => "fee-" + f);
      }
      return note("error", "Not added", refusedText(res, "fee"));
    });
    main.append(form);
    resetForm();
    if (!(state.transaction_types || []).length) {
      // The list offers the Transaction types master table, narrowed to what this location supports.
      const none = banner("info", "No transaction types are selected for this location yet.",
        "The list offers the transaction types ticked for this location. Tick them first, then add fees here.", "fc-no-types");
      none.append(h("a", { className: "banner__link", id: "fc-go-supported", href: "#/locations/" + id + "/supported-types" }, "Go to Supported types"));
      form.before(none);
    }
  }

  async function act(fee, action) {
    main.querySelector("#fc-result")?.remove();
    confirming = null;
    let res;
    try {
      res = await api(base + "/" + encodeURIComponent(fee.fee_id) + "/" + action, {
        method: "POST",
        headers: { "if-match": '"' + String(fee.row_version) + '"' },
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      drawGrid();
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    const done = { deactivate: "Deactivated", delete: "Deleted" }[action];
    if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
      drawGrid();
      return note("error", "Not " + done.toLowerCase(), res.body.fields[0].code);
    }
    if (res.status !== 200) {
      drawGrid();
      return note("error", "Not " + done.toLowerCase(), refusedText(res, "fee"));
    }
    state = res.body;
    drawGrid();
    const what = { deactivate: "The fee is inactive and no longer shows in the list.", delete: "The fee was removed from the list." }[action];
    return note("info", done, what);
  }

  function drawGrid() {
    // Only fees that are switched on are listed: Active and Future. An inactive fee stays in the database,
    // and so does one a newer fee has replaced: it leaves the list on the day the newer one takes effect.
    const all = Array.isArray(state.fees) ? state.fees : [];
    const fees = all.filter((f) => f.is_active === true && !replacedByNewer(f, all, startDay()));
    const table = h("table", { className: "data mt-table fc-table" });
    table.append(h("caption", { className: "sr-only" }, "Fees"));
    const cols = ["Transaction type", "Player tier", "Terminal type", "Amount range", "Fee", "Effective from", "Status"];
    if (canEdit || canDelete) cols.push("Actions");
    const headRow = h("tr");
    for (const name of cols) headRow.append(h("th", { scope: "col" }, name));
    const thead = h("thead");
    thead.append(headRow);
    const tbody = h("tbody");
    if (!fees.length) {
      const tr = h("tr", { className: "no-results" });
      tr.append(h("td", { colSpan: cols.length }, "No fees yet."));
      tbody.append(tr);
    }
    for (const fee of fees) {
      const tr = h("tr", { "data-fee-id": fee.fee_id });
      const status = h("td", { "data-label": "Status" });
      const stateName = feeStatus(fee, startDay());
      status.append(stateName === "Future" ? h("span", { className: "badge badge--future" }, "Future") : statusBadge(stateName === "Active"));
      tr.append(
        h("td", { "data-label": "Transaction type" }, fee.transaction_type_name || ""),
        h("td", { "data-label": "Player tier" }, fee.tier_id ? fee.tier_name || "" : "General"),
        h("td", { "data-label": "Terminal type" }, fee.terminal_type_id ? fee.terminal_type_name || "" : "All"),
        h("td", { "data-label": "Amount range", className: "fc-num" }, amountRange(fee)),
        h("td", { "data-label": "Fee", className: "fc-num" }, feeWords(fee)),
        h("td", { "data-label": "Effective from", className: "fc-num" }, fee.effective_from || ""),
        status,
      );
      if (canEdit || canDelete) {
        const td = h("td", { className: "mt-actions" });
        const label = (fee.transaction_type_name || "fee") + " " + amountRange(fee);
        if (confirming === fee.fee_id) {
          const yes = h("button", { type: "button", className: "mt-action fc-danger", "aria-label": "Confirm delete " + label }, "Confirm delete");
          yes.addEventListener("click", () => act(fee, "delete"));
          const no = h("button", { type: "button", className: "mt-action", "aria-label": "Keep " + label }, "Keep");
          no.addEventListener("click", () => {
            confirming = null;
            drawGrid();
          });
          td.append(yes, no);
        } else {
          // No Edit: a fee is deactivated or deleted, and its replacement is added as a new fee.
          // Deactivate needs Edit on the Fees row; Delete needs Delete.
          if (canEdit) {
            const toggle = h("button", { type: "button", className: "mt-action", "aria-label": "Deactivate " + label }, "Deactivate");
            toggle.addEventListener("click", () => act(fee, "deactivate"));
            td.append(toggle);
          }
          if (canDelete) {
            const del = h("button", { type: "button", className: "mt-action", "aria-label": "Delete " + label }, "Delete");
            del.addEventListener("click", () => {
              main.querySelector("#fc-result")?.remove();
              confirming = fee.fee_id;
              drawGrid();
            });
            td.append(del);
          }
        }
        tr.append(td);
      }
      tbody.append(tr);
    }
    table.append(thead, tbody);
    gridHost.replaceChildren(table);
  }

  drawGrid();
  main.append(gridHost);
}
