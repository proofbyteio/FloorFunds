// Dynamic pricing (owner request 2026-12-06): one screen that belongs to one location.
//   #/locations/{id}/pricing   the location's pricing rules: add box on top, rule list, the week
//                              view, then Test a price
// A rule changes the fee from Fee configuration for a time: every week on chosen days between two
// times, or once for a named event. Times are on the location's own clock. One rule applies at a time.
// Who may add, deactivate and delete is the Dynamic pricing row in Roles & permissions. The server
// decides (can_edit and can_delete in each GET, and every write); this page only reflects it.
// Nothing is removed from the database: a rule is deactivated or deleted, and a deleted rule is kept
// by the server and only hidden.
// Client checks mirror LoginConfigApi.DynamicPricing.cs; the server is authoritative.
import { pageKit } from "./master-table.mjs";
import { money, percent } from "./fee-config.mjs";

const { h, banner, clearErrors, renderErrors, statusBadge } = pageKit;

export const DAY_NAMES = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
/** The order the days are shown in: Monday first. */
export const DAY_ORDER = [1, 2, 3, 4, 5, 6, 0];

const MSG = {
  name: "Enter a name for this rule, such as Friday night.",
  nameLong: "Rule name must be 100 characters or fewer.",
  days: "Choose at least one day.",
  start: "Enter the start time as HH:MM on the 24-hour clock, like 18:00.",
  end: "Enter the end time as HH:MM on the 24-hour clock, like 23:00. Use 24:00 for midnight.",
  endLow: "End time must be later than start time on the same day. For a rule that runs past midnight, add a second rule for the next day.",
  starts: "Enter the date and time the event starts.",
  ends: "Enter the date and time the event ends.",
  endsLow: "The event must end after it starts.",
  fixed: "Enter the fixed fee as an amount, such as 5.00. Enter 0 to waive the fee.",
  lowerPct: "Enter the percentage to lower the fee by, more than 0 and up to 100. 100 waives the fee.",
  raisePct: "Enter the percentage to raise the fee by, more than 0 and up to 1000.",
  amount: "Enter the amount to change the fee by, such as 2.00.",
  effective: "Enter the date this rule takes effect.",
  past: "Effective from cannot be before today.",
  testType: "Choose a transaction type.",
  testAmount: "Enter the transaction amount, such as 200.00.",
  testAt: "Enter the date and time to test.",
};
const MONEY_RE = /^\d{1,10}(\.\d{1,2})?$/;
const PERCENT_RE = /^\d{1,4}(\.\d{1,3})?$/;
const CLOCK_RE = /^(([01]\d|2[0-3]):[0-5]\d|24:00)$/;
const MOMENT_RE = /^\d{4}-\d{2}-\d{2}T([01]\d|2[0-3]):[0-5]\d$/;

/** "18:00" -> 1080, "24:00" -> 1440; null when it is not a clock time. */
export function clockMinutes(text) {
  const t = String(text ?? "").trim();
  if (!CLOCK_RE.test(t)) return null;
  return Number(t.slice(0, 2)) * 60 + Number(t.slice(3));
}

/** 1080 -> "18:00", 1440 -> "24:00" */
export function minutesClock(n) {
  const m = Number(n);
  if (!Number.isInteger(m) || m < 0 || m > 1440) return "";
  return String(Math.floor(m / 60)).padStart(2, "0") + ":" + String(m % 60).padStart(2, "0");
}

function realMoment(text) {
  if (!MOMENT_RE.test(text)) return false;
  const d = new Date(text + ":00Z");
  return !Number.isNaN(d.getTime()) && d.toISOString().slice(0, 16) === text;
}

function realDate(text) {
  return /^\d{4}-\d{2}-\d{2}$/.test(text) && realMoment(text + "T00:00");
}

/**
 * Turns what was typed for a rule into the request body, or the field errors that stop it.
 * @param {Record<string, any>} raw  days is an array of day numbers (0 = Sunday)
 */
export function readRule(raw) {
  const fields = [];
  const text = (k) => String(raw[k] ?? "").trim();
  const name = text("name");
  if (!name) fields.push({ field: "name", code: MSG.name });
  else if ([...name].length > 100) fields.push({ field: "name", code: MSG.nameLong });
  const kind = text("kind") === "event" ? "event" : "weekly";
  const body = {
    name,
    kind,
    transaction_type_id: text("transaction_type_id") || null,
    tier_id: text("tier_id") || null,
    terminal_type_id: text("terminal_type_id") || null,
  };
  if (kind === "weekly") {
    const days = [...new Set((Array.isArray(raw.days) ? raw.days : []).map(Number))]
      .filter((d) => Number.isInteger(d) && d >= 0 && d <= 6).sort((a, b) => a - b);
    if (!days.length) fields.push({ field: "days", code: MSG.days });
    const start = clockMinutes(raw.start_time);
    const end = clockMinutes(raw.end_time);
    if (start === null || start === 1440) fields.push({ field: "start_time", code: MSG.start });
    if (end === null || end === 0) fields.push({ field: "end_time", code: MSG.end });
    else if (start !== null && start !== 1440 && end <= start) fields.push({ field: "end_time", code: MSG.endLow });
    Object.assign(body, { days, start_time: text("start_time"), end_time: text("end_time") });
  } else {
    const starts = text("starts_at");
    const ends = text("ends_at");
    if (!realMoment(starts)) fields.push({ field: "starts_at", code: MSG.starts });
    if (!realMoment(ends)) fields.push({ field: "ends_at", code: MSG.ends });
    else if (realMoment(starts) && ends <= starts) fields.push({ field: "ends_at", code: MSG.endsLow });
    Object.assign(body, { starts_at: starts, ends_at: ends });
  }
  const effect = ["percent", "amount", "fixed"].includes(text("effect")) ? text("effect") : "percent";
  const direction = text("direction") === "lower" ? "lower" : "raise";
  const value = text("effect_value");
  if (effect === "fixed") {
    if (!MONEY_RE.test(value)) fields.push({ field: "effect_value", code: MSG.fixed });
  } else if (effect === "percent") {
    const limit = direction === "lower" ? 100 : 1000;
    if (!(PERCENT_RE.test(value) && Number(value) > 0 && Number(value) <= limit)) {
      fields.push({ field: "effect_value", code: direction === "lower" ? MSG.lowerPct : MSG.raisePct });
    }
  } else if (!(MONEY_RE.test(value) && Number(value) > 0)) {
    fields.push({ field: "effect_value", code: MSG.amount });
  }
  Object.assign(body, { effect, effect_value: value });
  if (effect !== "fixed") body.direction = direction;
  const effective = text("effective_from");
  if (!realDate(effective)) fields.push({ field: "effective_from", code: MSG.effective });
  body.effective_from = effective;
  return fields.length ? { body: null, fields } : { body, fields };
}

/** "2026-12-31T20:00" -> "2026-12-31 20:00" */
function moment(text) {
  return typeof text === "string" ? text.replace("T", " ") : "";
}

/** The days of a weekly rule, in words: "Every day", "Mon to Fri", "Fri, Sat". */
export function daysWords(days) {
  const set = new Set((days || []).map(Number));
  const picked = DAY_ORDER.filter((d) => set.has(d));
  if (picked.length === 7) return "Every day";
  if (!picked.length) return "";
  const at = picked.map((d) => DAY_ORDER.indexOf(d));
  const run = at.every((p, i) => i === 0 || p === at[i - 1] + 1);
  if (run && picked.length >= 3) return DAY_NAMES[picked[0]] + " to " + DAY_NAMES[picked[picked.length - 1]];
  return picked.map((d) => DAY_NAMES[d]).join(", ");
}

/** When a rule applies, in words. */
export function whenWords(rule) {
  if (rule.kind === "event") return moment(rule.starts_at) + " to " + moment(rule.ends_at);
  return daysWords(rule.days) + ", " + minutesClock(rule.start_minute) + " to " + minutesClock(rule.end_minute);
}

/** What a rule does to the fee, in words: "Raise 10%", "Lower 2.00", "Fixed fee 5.00", "Fee waived". */
export function effectWords(rule) {
  const v = Number(rule.effect_value);
  if (rule.effect === "fixed") return v === 0 ? "Fee waived" : "Fixed fee " + money(v);
  const dir = v < 0 ? "Lower " : "Raise ";
  if (rule.effect === "percent") return v === -100 ? "Fee waived" : dir + percent(Math.abs(v));
  return dir + money(Math.abs(v));
}

/** Who a rule is for, in words. */
export function scopeWords(rule) {
  return [
    rule.transaction_type_id ? rule.transaction_type_name || "" : "All transaction types",
    rule.tier_id ? rule.tier_name || "" : "All tiers",
    rule.terminal_type_id ? rule.terminal_type_name || "" : "All terminals",
  ].join(" · ");
}

/**
 * The status a rule shows: "Inactive" when switched off, "Ended" for an event that is over, "Future"
 * when its effective-from date or its event start is still to come, otherwise "Active".
 * @param {string} nowText  the moment on the location's clock, "yyyy-mm-ddThh:mm"
 */
export function ruleStatus(rule, nowText) {
  if (rule?.is_active !== true) return "Inactive";
  const today = String(nowText || "").slice(0, 10);
  if (rule.kind === "event" && typeof rule.ends_at === "string" && rule.ends_at <= nowText) return "Ended";
  if (typeof rule.effective_from === "string" && rule.effective_from > today) return "Future";
  if (rule.kind === "event" && typeof rule.starts_at === "string" && rule.starts_at > nowText) return "Future";
  return "Active";
}

/** The answer of Test a price, as lines of [label, value]. */
export function priceLines(result) {
  if (result?.error === "no_fee") return [["Result", "No fee is set up for this transaction."]];
  if (result?.error) return [["Result", "This amount cannot be priced."]];
  const lines = [
    ["Tested for", moment(result.at)],
    ["Fee from Fee configuration", money(result.table_fee)],
  ];
  if (result.dynamic_pricing !== true) lines.push(["Rule applied", "None. Dynamic pricing is switched off for this location."]);
  else if (!result.rule_id) lines.push(["Rule applied", "None at this time"]);
  else lines.push(["Rule applied", (result.rule_name || "") + " (" + effectWords(result) + ")"]);
  lines.push(["Fee charged", money(result.fee)]);
  if (result.rule_id && result.max_fee !== null && result.max_fee !== undefined && Number(result.fee) === Number(result.max_fee)) {
    lines.push(["Note", "Held at this fee's maximum of " + money(result.max_fee) + "."]);
  }
  return lines;
}

const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/** "2026-12-07", 3 -> "2026-12-10". Calendar days only; no clock or time zone is involved. */
export function addDays(dateText, n) {
  const d = new Date(dateText + "T00:00:00Z");
  if (Number.isNaN(d.getTime())) return "";
  d.setUTCDate(d.getUTCDate() + Number(n));
  return d.toISOString().slice(0, 10);
}

/** The Monday of the week a date is in: "2026-12-11" -> "2026-12-07". */
export function weekStartOf(dateText) {
  const d = new Date(String(dateText).slice(0, 10) + "T00:00:00Z");
  if (Number.isNaN(d.getTime())) return "";
  return addDays(d.toISOString().slice(0, 10), -((d.getUTCDay() + 6) % 7));
}

/** "2026-12-07" -> "7 Dec to 13 Dec 2026" */
export function weekWords(weekStart) {
  const end = addDays(weekStart, 6);
  if (!end) return "";
  const part = (t, year) => Number(t.slice(8)) + " " + MONTHS[Number(t.slice(5, 7)) - 1] + (year ? " " + t.slice(0, 4) : "");
  return part(weekStart, weekStart.slice(0, 4) !== end.slice(0, 4)) + " to " + part(end, true);
}

/** Whether a rule raises the fee, lowers it, or sets it: "raise", "lower" or "fixed". */
export function effectTone(rule) {
  if (rule?.effect === "fixed") return "fixed";
  return Number(rule?.effect_value) < 0 ? "lower" : "raise";
}

/**
 * The week view: for each day from Monday to Sunday, the stretches of that day each switched-on
 * rule covers. A weekly rule shows on its days from its effective-from date. An event shows on the
 * days it touches, cut at midnight. Stretches that overlap sit side by side: `lane` of `lanes`.
 * @param {any[]} rules
 * @param {string} weekStart  the Monday, "yyyy-mm-dd"
 * @returns {{date: string, day: number, blocks: {rule: any, start: number, end: number, lane: number, lanes: number}[]}[]}
 */
export function weekBlocks(rules, weekStart) {
  const out = [];
  for (let i = 0; i < 7; i++) {
    const date = addDays(weekStart, i);
    const day = DAY_ORDER[i];
    const blocks = [];
    for (const rule of Array.isArray(rules) ? rules : []) {
      if (rule?.is_active !== true) continue;
      if (typeof rule.effective_from === "string" && rule.effective_from > date) continue;
      let start = null;
      let end = null;
      if (rule.kind === "event") {
        const from = String(rule.starts_at || "");
        const to = String(rule.ends_at || "");
        if (!MOMENT_RE.test(from) || !MOMENT_RE.test(to)) continue;
        if (to <= date + "T00:00" || from >= addDays(date, 1) + "T00:00") continue;
        start = from.slice(0, 10) < date ? 0 : clockMinutes(from.slice(11));
        end = to.slice(0, 10) > date ? 1440 : clockMinutes(to.slice(11));
      } else {
        if (!(rule.days || []).map(Number).includes(day)) continue;
        start = Number(rule.start_minute);
        end = Number(rule.end_minute);
      }
      if (!Number.isFinite(start) || !Number.isFinite(end) || end <= start) continue;
      blocks.push({ rule, start, end, lane: 0, lanes: 1 });
    }
    blocks.sort((a, b) => a.start - b.start || b.end - a.end || String(a.rule.name).localeCompare(String(b.rule.name)));
    // Stretches that touch form a group; each group is as wide as its own number of lanes.
    let group = [];
    let groupEnd = -1;
    let laneEnds = [];
    const close = () => { for (const b of group) b.lanes = laneEnds.length; };
    for (const b of blocks) {
      if (b.start >= groupEnd) {
        close();
        group = [];
        laneEnds = [];
      }
      let lane = laneEnds.findIndex((e) => e <= b.start);
      if (lane < 0) lane = laneEnds.length;
      laneEnds[lane] = b.end;
      b.lane = lane;
      group.push(b);
      groupEnd = Math.max(groupEnd, b.end);
    }
    close();
    out.push({ date, day, blocks });
  }
  return out;
}

function notFound(main) {
  main.replaceChildren(h("h1", {}, "Not found"), h("p", {}, "That record is not available."));
}

function refusedText(res) {
  if (res.status === 404) return "That rule is no longer in the list. Reload the page.";
  if (res.status === 409 && res.body?.error === "concurrency_conflict") {
    return "Someone else changed this rule while you were working. Reload the page to see their change, then try again.";
  }
  if (res.status === 409 && res.body?.error === "org_inactive") return "This location is inactive, so this can't be changed.";
  return "The server refused the request.";
}

/**
 * A location's pricing rules: #/locations/{id}/pricing.
 * @param {{
 *   main: HTMLElement,
 *   api: (path: string, opts?: any) => Promise<{status: number, body?: any}>,
 *   id: string,
 *   denied: () => void,
 *   setCrumbs?: (parts: {label: string, href?: string}[]) => void,
 *   setViewOnlyChrome?: (on: boolean) => void,
 * }} ctx
 */
export async function showDynamicPricing(ctx) {
  const { main, api, id, denied } = ctx;
  const base = "/api/orgs/locations/" + encodeURIComponent(id) + "/pricing-rules";
  const got = await api(base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200) return notFound(main);
  let state = got.body;
  const canEdit = state.can_edit === true;
  const canDelete = state.can_delete === true;
  ctx.setViewOnlyChrome?.(!canEdit);

  ctx.setCrumbs?.([
    { label: "Locations", href: "#/locations" },
    { label: state.name || "Location", href: "#/locations/" + id },
    { label: "Dynamic pricing" },
  ]);
  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, "Dynamic pricing"));
  pageHead.append(h("p", { className: "page-lead" }, [state.name, state.client_name].filter(Boolean).join(" · ")));
  main.replaceChildren(pageHead);
  main.append(h("p", { className: "fc-lead" },
    "Rules that raise or lower the fee from Fee configuration at set times. One rule applies at a time: an event wins over a weekly rule, then the rule for the most specific tier, terminal type and transaction type. The fee never goes above its maximum."));
  main.append(h("p", { className: "fc-lead", id: "dp-clock" },
    "Times are on this location's clock" + (state.time_zone ? " (" + state.time_zone + ")" : "") + ". It is now " + moment(state.now) + " there."));
  if (state.dynamic_pricing !== true) {
    const off = banner("info", "Dynamic pricing is switched off for this location.",
      "Rules can be set up now. They change the fee only after Enable dynamic pricing is ticked in Location options.", "dp-off");
    off.append(h("a", { className: "banner__link", id: "dp-go-options", href: "#/locations/" + id + "/options" }, "Go to Location options"));
    main.append(off);
  }
  if (!canEdit) {
    main.append(banner("info", state.status === "inactive" ? "This location is inactive, so this can't be changed." : "You can view this but not change it.", "", "banner-view-only"));
  }

  /** The rule whose Delete was clicked once and now waits for the second click. */
  let confirming = null;
  let form = null;
  const controls = {};
  const gridHost = h("div", { className: "list-card fc-card" });
  const weekHost = h("section", { className: "card dp-week", "aria-labelledby": "dp-week-title" });
  /** The Monday of the week the week view shows. */
  let weekStart = weekStartOf(state.today || String(state.now || "").slice(0, 10));

  function note(kind, title, text) {
    main.querySelector("#fc-result")?.remove();
    (form || gridHost).before(banner(kind, title, text, "fc-result"));
  }

  function fillSelect(select, first, offered, idKey) {
    select.replaceChildren();
    select.append(h("option", { value: "" }, first));
    for (const o of offered || []) select.append(h("option", { value: o[idKey] }, o.name));
    select.value = "";
  }

  const select = (options) => {
    const s = h("select", { className: "field__input" });
    for (const [value, label] of options || []) s.append(h("option", { value }, label));
    return s;
  };
  const input = (type, attrs) => h("input", { type, className: "field__input", autocomplete: "off", ...attrs });

  /** One labelled control in a grid; `prefix` keeps the ids of the two forms apart. */
  function addField(grid, store, prefix, key, label, span, control, hint) {
    const cid = prefix + key;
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
    store[key] = control;
    return wrap;
  }

  if (canEdit) {
    form = h("form", { className: "card partner-form master-form fee-form", noValidate: true });
    const sec = h("section", { className: "section", "aria-labelledby": "dp-form-title" });
    const grid = h("div", { className: "grid" });
    const wraps = {};
    const field = (key, label, span, control, hint) => { wraps[key] = addField(grid, controls, "dp-", key, label, span, control, hint); };

    field("name", "Rule name", 4, input("text", { maxLength: 100, placeholder: "Friday night" }));
    field("kind", "Applies", 2, select([["weekly", "Every week"], ["event", "One-time event"]]));
    field("transaction_type_id", "Transaction type", 3, select());
    field("tier_id", "Player tier", 3, select());
    field("terminal_type_id", "Terminal type", 2, select());

    // Days: a group of tick boxes, not one control.
    const daysWrap = h("fieldset", { className: "field span-8 dp-days", id: "dp-days" });
    daysWrap.append(h("legend", {}, "Days"));
    controls.days = [];
    for (const d of DAY_ORDER) {
      const cb = h("input", { type: "checkbox", id: "dp-day-" + d, value: String(d) });
      const lab = h("label", { className: "dp-day", htmlFor: "dp-day-" + d });
      lab.append(cb, document.createTextNode(" " + DAY_NAMES[d]));
      daysWrap.append(lab);
      controls.days.push(cb);
    }
    grid.append(daysWrap);
    wraps.days = daysWrap;
    field("start_time", "From", 2, input("text", { maxLength: 5, placeholder: "18:00", inputMode: "numeric" }));
    field("end_time", "To", 2, input("text", { maxLength: 5, placeholder: "23:00", inputMode: "numeric" }));
    field("starts_at", "Event starts", 3, input("datetime-local"));
    field("ends_at", "Event ends", 3, input("datetime-local"));

    field("effective_from", "Effective from", 2, input("date"));
    field("effect", "Change", 3, select([["percent", "By a percentage"], ["amount", "By an amount"], ["fixed", "Set a fixed fee"]]));
    field("direction", "Direction", 3, select([["raise", "Raise the fee"], ["lower", "Lower the fee"]]));
    field("effect_value", "Value", 2, input("text", { maxLength: 13, inputMode: "decimal" }));

    function showKind() {
      const weekly = controls.kind.value !== "event";
      for (const k of ["days", "start_time", "end_time"]) wraps[k].hidden = !weekly;
      for (const k of ["starts_at", "ends_at"]) wraps[k].hidden = weekly;
      wraps.direction.hidden = controls.effect.value === "fixed";
      controls.effect_value.placeholder = controls.effect.value === "percent" ? "10" : controls.effect.value === "amount" ? "2.00" : "5.00";
    }
    controls.kind.addEventListener("change", showKind);
    controls.effect.addEventListener("change", showKind);

    sec.append(h("h2", { className: "section-title", id: "dp-form-title" }, "Add a rule"), grid);
    const actions = h("div", { className: "actions" });
    const submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    submit.append(h("span", { className: "btn-primary__press" }, "Add"));
    actions.append(submit);
    form.append(sec, actions);

    const resetForm = () => {
      clearErrors(form);
      controls.name.value = "";
      controls.kind.value = "weekly";
      fillSelect(controls.transaction_type_id, "All", state.transaction_types, "value_id");
      fillSelect(controls.tier_id, "All", state.tiers, "tier_id");
      fillSelect(controls.terminal_type_id, "All", state.terminal_types, "value_id");
      for (const cb of controls.days) cb.checked = false;
      for (const k of ["start_time", "end_time", "starts_at", "ends_at", "effect_value"]) controls[k].value = "";
      controls.effect.value = "percent";
      controls.direction.value = "raise";
      controls.effective_from.value = state.today || "";
      controls.effective_from.min = state.today || "";
      showKind();
    };

    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      clearErrors(form);
      main.querySelector("#fc-result")?.remove();
      const raw = { days: controls.days.filter((cb) => cb.checked).map((cb) => Number(cb.value)) };
      for (const [k, c] of Object.entries(controls)) if (c && !Array.isArray(c) && "value" in c) raw[k] = c.value;
      const read = readRule(raw);
      if (!read.body) return renderErrors(form, read.fields, (f) => "dp-" + f);
      if (state.today && read.body.effective_from < state.today) {
        return renderErrors(form, [{ field: "effective_from", code: MSG.past }], (f) => "dp-" + f);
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
        state = res.body;
        resetForm();
        drawGrid();
        return note("info", "Added", read.body.name + " was added.");
      }
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        return renderErrors(form, res.body.fields, (f) => "dp-" + f);
      }
      return note("error", "Not added", refusedText(res));
    });
    main.append(form);
    resetForm();
  }

  async function act(rule, action) {
    main.querySelector("#fc-result")?.remove();
    confirming = null;
    let res;
    try {
      res = await api(base + "/" + encodeURIComponent(rule.rule_id) + "/" + action, {
        method: "POST",
        headers: { "if-match": '"' + String(rule.row_version) + '"' },
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      drawGrid();
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    const done = { deactivate: "Deactivated", delete: "Deleted" }[action];
    if (res.status !== 200) {
      drawGrid();
      return note("error", "Not " + done.toLowerCase(), refusedText(res));
    }
    state = res.body;
    drawGrid();
    return note("info", done, action === "delete" ? "The rule was removed from the list." : "The rule is inactive and no longer shows in the list.");
  }

  function drawGrid() {
    // Only rules that are switched on are listed. An event that is over stays until it is deactivated or deleted.
    const rules = (Array.isArray(state.rules) ? state.rules : []).filter((r) => r.is_active === true);
    const table = h("table", { className: "data mt-table fc-table" });
    table.append(h("caption", { className: "sr-only" }, "Pricing rules"));
    const cols = ["Rule", "Applies to", "When", "Change", "Effective from", "Status"];
    if (canEdit || canDelete) cols.push("Actions");
    const headRow = h("tr");
    for (const name of cols) headRow.append(h("th", { scope: "col" }, name));
    const thead = h("thead");
    thead.append(headRow);
    const tbody = h("tbody");
    if (!rules.length) {
      const tr = h("tr", { className: "no-results" });
      tr.append(h("td", { colSpan: cols.length }, "No pricing rules yet."));
      tbody.append(tr);
    }
    for (const rule of rules) {
      const tr = h("tr", { "data-rule-id": rule.rule_id });
      const status = h("td", { "data-label": "Status" });
      const stateName = ruleStatus(rule, state.now);
      status.append(stateName === "Active" ? statusBadge(true)
        : h("span", { className: stateName === "Future" ? "badge badge--future" : "badge" }, stateName));
      const nameCell = h("td", { "data-label": "Rule" }, rule.name || "");
      nameCell.append(h("span", { className: "dp-kind" }, rule.kind === "event" ? "Event" : "Every week"));
      tr.append(
        nameCell,
        h("td", { "data-label": "Applies to" }, scopeWords(rule)),
        h("td", { "data-label": "When", className: "fc-num" }, whenWords(rule)),
        h("td", { "data-label": "Change", className: "fc-num" }, effectWords(rule)),
        h("td", { "data-label": "Effective from", className: "fc-num" }, rule.effective_from || ""),
        status,
      );
      if (canEdit || canDelete) {
        const td = h("td", { className: "mt-actions" });
        if (confirming === rule.rule_id) {
          const yes = h("button", { type: "button", className: "mt-action fc-danger", "aria-label": "Confirm delete " + rule.name }, "Confirm delete");
          yes.addEventListener("click", () => act(rule, "delete"));
          const no = h("button", { type: "button", className: "mt-action", "aria-label": "Keep " + rule.name }, "Keep");
          no.addEventListener("click", () => {
            confirming = null;
            drawGrid();
          });
          td.append(yes, no);
        } else {
          // No Edit: a rule is deactivated or deleted, and its replacement is added as a new rule.
          if (canEdit) {
            const off = h("button", { type: "button", className: "mt-action", "aria-label": "Deactivate " + rule.name }, "Deactivate");
            off.addEventListener("click", () => act(rule, "deactivate"));
            td.append(off);
          }
          if (canDelete) {
            const del = h("button", { type: "button", className: "mt-action", "aria-label": "Delete " + rule.name }, "Delete");
            del.addEventListener("click", () => {
              main.querySelector("#fc-result")?.remove();
              confirming = rule.rule_id;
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
    drawWeek();
  }

  /** The week view: seven day columns, midnight at the top, one block per stretch a rule covers. */
  function drawWeek() {
    const thisWeek = weekStartOf(state.today || String(state.now || "").slice(0, 10));
    const head = h("div", { className: "dp-week__head" });
    head.append(h("h2", { className: "section-title", id: "dp-week-title" }, "Week view"));
    const nav = h("div", { className: "dp-week__nav" });
    const go = (label, to, id) => {
      const b = h("button", { type: "button", className: "button button--secondary btn-secondary", id }, label);
      b.disabled = to === weekStart;
      b.addEventListener("click", () => {
        weekStart = to;
        drawWeek();
        weekHost.querySelector("#" + id)?.focus();
      });
      return b;
    };
    nav.append(
      go("Previous week", addDays(weekStart, -7), "dp-week-prev"),
      go("This week", thisWeek, "dp-week-this"),
      go("Next week", addDays(weekStart, 7), "dp-week-next"),
    );
    head.append(h("p", { className: "dp-week__range", id: "dp-week-range", "aria-live": "polite" }, weekWords(weekStart)), nav);

    const days = weekBlocks(state.rules, weekStart);
    const scroll = h("div", { className: "dp-week__scroll" });
    const grid = h("div", { className: "dp-week__grid" });
    const hours = h("div", { className: "dp-week__hours", "aria-hidden": "true" });
    hours.append(h("div", { className: "dp-week__dayname" }, ""));
    const ruler = h("div", { className: "dp-week__ruler" });
    for (let hr = 0; hr < 24; hr += 3) {
      const tick = h("span", { className: "dp-week__tick" }, minutesClock(hr * 60));
      tick.style.top = (hr / 24 * 100) + "%";
      ruler.append(tick);
    }
    hours.append(ruler);
    grid.append(hours);
    const nowDate = String(state.now || "").slice(0, 10);
    for (const d of days) {
      const col = h("div", { className: "dp-week__day" + (d.date === nowDate ? " is-today" : "") });
      const label = DAY_NAMES[d.day] + " " + Number(d.date.slice(8));
      col.append(h("div", { className: "dp-week__dayname" }, label));
      const lane = h("ul", { className: "dp-week__lane", "aria-label": label + (d.blocks.length ? "" : ": no rules") });
      for (const b of d.blocks) {
        const li = h("li", { className: "dp-block dp-block--" + effectTone(b.rule) + (b.rule.kind === "event" ? " dp-block--event" : "") });
        li.dataset.ruleId = b.rule.rule_id;
        li.style.top = (b.start / 1440 * 100) + "%";
        li.style.height = ((b.end - b.start) / 1440 * 100) + "%";
        li.style.left = (b.lane / b.lanes * 100) + "%";
        li.style.width = (100 / b.lanes) + "%";
        const full = (b.rule.name || "") + ": " + effectWords(b.rule) + ", " + minutesClock(b.start) + " to " + minutesClock(b.end)
          + (b.rule.kind === "event" ? ", event" : "") + ". " + scopeWords(b.rule) + ".";
        li.title = full;
        li.append(
          h("span", { className: "dp-block__name", "aria-hidden": "true" }, b.rule.name || ""),
          h("span", { className: "dp-block__what", "aria-hidden": "true" }, effectWords(b.rule)),
          h("span", { className: "sr-only" }, full),
        );
        lane.append(li);
      }
      if (d.date === nowDate && MOMENT_RE.test(String(state.now || ""))) {
        const line = h("li", { className: "dp-week__now", "aria-hidden": "true" });
        line.style.top = (clockMinutes(state.now.slice(11)) / 1440 * 100) + "%";
        lane.append(line);
      }
      col.append(lane);
      grid.append(col);
    }
    scroll.append(grid);
    const legend = h("p", { className: "dp-week__legend" });
    for (const [tone, words] of [["raise", "Raises the fee"], ["lower", "Lowers the fee"], ["fixed", "Fixed fee"], ["event", "One-time event"]]) {
      const key = h("span", { className: "dp-week__key" });
      key.append(h("span", { className: "dp-swatch dp-block--" + (tone === "event" ? "raise dp-block--event" : tone), "aria-hidden": "true" }), document.createTextNode(words));
      legend.append(key);
    }
    weekHost.replaceChildren(
      head,
      scroll,
      legend,
      h("p", { className: "fc-lead dp-week__foot" },
        "Where rules overlap they sit side by side; only one applies: an event first, then the most specific rule. Inactive rules are not shown."),
    );
  }

  drawGrid();
  main.append(gridHost, weekHost);

  // ---- Test a price: anyone who can see the rules can ask what a transaction would be charged. ----
  const test = h("form", { className: "card partner-form master-form fee-form dp-test", noValidate: true });
  const tsec = h("section", { className: "section", "aria-labelledby": "dp-test-title" });
  const tgrid = h("div", { className: "grid" });
  const t = {};
  addField(tgrid, t, "dpt-", "transaction_type_id", "Transaction type", 3, select());
  addField(tgrid, t, "dpt-", "tier_id", "Player tier", 3, select());
  addField(tgrid, t, "dpt-", "terminal_type_id", "Terminal type", 2, select());
  addField(tgrid, t, "dpt-", "amount", "Amount", 2, input("text", { maxLength: 13, inputMode: "decimal", placeholder: "200.00" }));
  addField(tgrid, t, "dpt-", "at", "Date and time", 3, input("datetime-local"), "(blank for now)");
  fillSelect(t.transaction_type_id, (state.transaction_types || []).length ? "Select…" : "None selected for this location", state.transaction_types, "value_id");
  fillSelect(t.tier_id, "General (no player card)", state.tiers, "tier_id");
  fillSelect(t.terminal_type_id, "Any", state.terminal_types, "value_id");
  tsec.append(h("h2", { className: "section-title", id: "dp-test-title" }, "Test a price"),
    h("p", { className: "fc-lead" }, "See what a transaction would be charged at a chosen time. Nothing is saved."), tgrid);
  const tactions = h("div", { className: "actions" });
  const tsubmit = h("button", { type: "submit", className: "button button--secondary btn-secondary" }, "Test");
  tactions.append(tsubmit);
  const out = h("dl", { className: "dp-result", id: "dp-test-result", hidden: true });
  test.append(tsec, tactions, out);
  test.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    clearErrors(test);
    out.hidden = true;
    const fields = [];
    if (!t.transaction_type_id.value) fields.push({ field: "transaction_type_id", code: MSG.testType });
    const amount = t.amount.value.trim();
    if (!MONEY_RE.test(amount)) fields.push({ field: "amount", code: MSG.testAmount });
    const at = t.at.value.trim().slice(0, 16);
    if (at && !realMoment(at)) fields.push({ field: "at", code: MSG.testAt });
    if (fields.length) return renderErrors(test, fields, (f) => "dpt-" + f);
    tsubmit.disabled = true;
    let res;
    try {
      res = await api(base + "/test", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({
          transaction_type_id: t.transaction_type_id.value,
          tier_id: t.tier_id.value || null,
          terminal_type_id: t.terminal_type_id.value || null,
          amount,
          at: at || null,
        }),
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      tsubmit.disabled = false;
      return;
    }
    tsubmit.disabled = false;
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
      return renderErrors(test, res.body.fields, (f) => "dpt-" + f);
    }
    if (res.status !== 200) return;
    out.replaceChildren();
    for (const [label, value] of priceLines(res.body)) out.append(h("dt", {}, label), h("dd", {}, value));
    out.hidden = false;
  });
  main.append(test);
}
