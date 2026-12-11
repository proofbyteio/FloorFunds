// Terminals (owner request 2026-12-10): the terminals of one location.
//   #/locations/{id}/terminals   the grid of terminals; New terminal and Edit open the form above it
// A terminal has a name, an identifier used once across all locations, a terminal type, and for each
// service (credit, debit, check, ATM) an optional processor with the ids that processor issued.
// Who may change them is the Terminals row in Roles & permissions (Edit). The server decides
// (can_edit in each GET, and every write); this page only reflects it.
// Nothing is removed from the database: a terminal is deactivated and can be activated again.
// Client checks mirror LoginConfigApi.Terminals.cs; the server is authoritative.
import { pageKit } from "./master-table.mjs";

const { h, banner, clearErrors, renderErrors, statusBadge } = pageKit;

/** The services a terminal may have a processor for, in form order, with the ids each processor issues. */
export const TERMINAL_SERVICES = [
  { prefix: "credit", label: "Credit", word: "credit", ids: [["tid", "terminal ID"], ["mid", "merchant ID"]] },
  { prefix: "debit", label: "Debit", word: "debit", ids: [["tid", "terminal ID"], ["mid", "merchant ID"]] },
  { prefix: "check", label: "Check", word: "check", ids: [["tid", "terminal ID"], ["mid", "merchant ID"]] },
  { prefix: "atm", label: "ATM", word: "ATM", ids: [["tid", "TID"]] },
];

const MSG = {
  name: "Enter a terminal name.",
  nameLong: "Terminal name must be 100 characters or fewer.",
  identifier: "Enter a terminal identifier.",
  identifierShape: "Terminal identifier can use letters, numbers, hyphens and underscores, up to 40 characters, and must start with a letter or number.",
  type: "Choose a terminal type.",
  id: "This id can use letters, numbers, hyphens and underscores, up to 40 characters.",
};
const IDENTIFIER_RE = /^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$/;
const PROCESSOR_ID_RE = /^[A-Za-z0-9_-]{1,40}$/;

/**
 * Turns what was typed for a terminal into the request body, or the field errors that stop it.
 * An id a processor issued is refused when that processor is not chosen.
 * @param {Record<string, string>} raw
 */
export function readTerminal(raw) {
  const fields = [];
  const text = (k) => String(raw[k] ?? "").trim();
  const name = text("name");
  if (!name) fields.push({ field: "name", code: MSG.name });
  else if ([...name].length > 100) fields.push({ field: "name", code: MSG.nameLong });
  const identifier = text("terminal_identifier");
  if (!identifier) fields.push({ field: "terminal_identifier", code: MSG.identifier });
  else if (!IDENTIFIER_RE.test(identifier)) fields.push({ field: "terminal_identifier", code: MSG.identifierShape });
  const type = text("terminal_type_id");
  if (!type) fields.push({ field: "terminal_type_id", code: MSG.type });
  const body = { name, terminal_identifier: identifier, terminal_type_id: type };
  for (const s of TERMINAL_SERVICES) {
    const processor = text(s.prefix + "_processor_id") || null;
    body[s.prefix + "_processor_id"] = processor;
    for (const [id] of s.ids) {
      const key = s.prefix + "_" + id;
      const value = text(key);
      if (value && !PROCESSOR_ID_RE.test(value)) fields.push({ field: key, code: MSG.id });
      else if (value && !processor) fields.push({ field: key, code: "Choose the " + s.word + " processor before entering this id." });
      body[key] = value || null;
    }
  }
  if (fields.length) return { body: null, fields };
  return { body, fields };
}

/** The processors of a terminal, in words: "Credit: Fiserv · ATM: NCR". Empty when none is set. */
export function processorWords(terminal) {
  return TERMINAL_SERVICES
    .filter((s) => terminal[s.prefix + "_processor_id"])
    .map((s) => s.label + ": " + (terminal[s.prefix + "_processor_name"] || "Unknown"))
    .join(" · ");
}

function notFound(main) {
  main.replaceChildren(h("h1", {}, "Not found"), h("p", {}, "That record is not available."));
}

function refusedText(res) {
  if (res.status === 404) return "That terminal is no longer in the list. Reload the page.";
  if (res.status === 409 && res.body?.error === "concurrency_conflict") {
    return "Someone else changed this terminal while you were working. Reload the page to see their change, then try again.";
  }
  if (res.status === 409 && res.body?.error === "org_inactive") return "This location is inactive, so this can't be changed.";
  return "The server refused the request.";
}

/**
 * A location's terminals: #/locations/{id}/terminals.
 * @param {{
 *   main: HTMLElement,
 *   api: (path: string, opts?: any) => Promise<{status: number, body?: any}>,
 *   id: string,
 *   denied: () => void,
 *   setCrumbs?: (parts: {label: string, href?: string}[]) => void,
 *   setViewOnlyChrome?: (on: boolean) => void,
 * }} ctx
 */
export async function showTerminals(ctx) {
  const { main, api, id, denied } = ctx;
  const base = "/api/orgs/locations/" + encodeURIComponent(id) + "/terminals";
  const got = await api(base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200) return notFound(main);
  let state = got.body;
  const canEdit = state.can_edit === true;
  ctx.setViewOnlyChrome?.(!canEdit);

  ctx.setCrumbs?.([
    { label: "Locations", href: "#/locations" },
    { label: state.name || "Location", href: "#/locations/" + id },
    { label: "Terminals" },
  ]);
  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, "Terminals"));
  pageHead.append(h("p", { className: "page-lead" }, [state.name, state.client_name].filter(Boolean).join(" · ")));
  main.replaceChildren(pageHead);
  main.append(h("p", { className: "fc-lead" },
    "The cage windows, kiosks and other devices at this location, and the processor each one uses. "
    + "A terminal identifier is used once across all locations."));
  if (!canEdit) {
    const why = state.status === "inactive"
      ? "This location is inactive, so this can't be changed."
      : "You can view this but not change it.";
    main.append(banner("info", why, "", "banner-view-only"));
  }

  /** The terminal being changed, or null while adding. */
  let editing = null;
  let form = null;
  let add = null;
  const controls = {};
  const gridHost = h("div", { className: "list-card fc-card" });

  function note(kind, title, text) {
    main.querySelector("#tm-result")?.remove();
    const at = form && !form.hidden ? form : bar;
    at.before(banner(kind, title, text, "tm-result"));
  }

  /**
   * Fills a select with the offered values. A value the terminal already has but that is no longer
   * offered (a retired type or processor) is kept as a choice, so saving another field does not lose it.
   */
  function fillSelect(select, first, offered, current, currentName) {
    select.replaceChildren();
    select.append(h("option", { value: "" }, first));
    for (const o of offered || []) select.append(h("option", { value: o.value_id }, o.name));
    if (current && !(offered || []).some((o) => o.value_id === current)) {
      select.append(h("option", { value: current }, (currentName || "Unknown") + " (no longer offered)"));
    }
    select.value = current || "";
  }

  function openForm(item) {
    editing = item;
    clearErrors(form);
    controls.name.value = item ? item.name || "" : "";
    controls.terminal_identifier.value = item ? item.terminal_identifier || "" : "";
    fillSelect(controls.terminal_type_id,
      (state.terminal_types || []).length ? "Select…" : "None selected for this location",
      state.terminal_types, item?.terminal_type_id, item?.terminal_type_name);
    for (const s of TERMINAL_SERVICES) {
      fillSelect(controls[s.prefix + "_processor_id"],
        (state.processors || []).length ? "None" : "No processors have been added",
        state.processors, item?.[s.prefix + "_processor_id"], item?.[s.prefix + "_processor_name"]);
      for (const [key] of s.ids) controls[s.prefix + "_" + key].value = item ? item[s.prefix + "_" + key] || "" : "";
    }
    controls.title.textContent = item ? "Change terminal" : "New terminal";
    controls.submitText.textContent = item ? "Save changes" : "Add terminal";
    form.hidden = false;
    add.hidden = true;
    controls.name.focus?.();
  }

  function closeForm() {
    editing = null;
    form.hidden = true;
    add.hidden = false;
  }

  // New terminal sits above the grid; the form opens only when it is asked for.
  const bar = h("div", { className: "tm-bar" });
  if (canEdit) {
    add = h("button", { type: "button", className: "button button--secondary btn-secondary", id: "tm-new" }, "+ New terminal");
    add.addEventListener("click", () => {
      main.querySelector("#tm-result")?.remove();
      openForm(null);
    });
    bar.append(add);

    form = h("form", { className: "card partner-form master-form tm-form", noValidate: true, hidden: true });
    const sec = h("section", { className: "section", "aria-labelledby": "tm-form-title" });
    controls.title = h("h2", { className: "section-title", id: "tm-form-title" }, "New terminal");
    const grid = h("div", { className: "grid" });
    const field = (key, label, span, control, hint) => {
      const cid = "tm-" + key;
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
    const input = (max) => h("input", { type: "text", className: "field__input", autocomplete: "off", maxLength: max });
    const select = () => h("select", { className: "field__input" });
    // The form grid has eight columns: the first row is name, identifier, type; then one row per service.
    field("name", "Terminal name", 3, input(100));
    field("terminal_identifier", "Terminal identifier", 3, input(40));
    field("terminal_type_id", "Terminal type", 2, select());
    for (const s of TERMINAL_SERVICES) {
      field(s.prefix + "_processor_id", s.label + " processor", 4, select(), "(optional)");
      for (const [key, word] of s.ids) field(s.prefix + "_" + key, s.label + " " + word, 2, input(40));
      // The ATM row has one id; an empty cell keeps every processor at the start of its own row.
      if (s.ids.length < 2) grid.append(h("div", { className: "field span-2 tm-gap", "aria-hidden": "true" }));
    }
    sec.append(controls.title, grid);
    const actions = h("div", { className: "actions" });
    const submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    controls.submitText = h("span", { className: "btn-primary__press" }, "Add terminal");
    submit.append(controls.submitText);
    const cancel = h("button", { type: "button", className: "button button--secondary btn-secondary" }, "Cancel");
    cancel.addEventListener("click", () => {
      main.querySelector("#tm-result")?.remove();
      closeForm();
    });
    actions.append(submit, cancel);
    form.append(sec, actions);

    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      clearErrors(form);
      main.querySelector("#tm-result")?.remove();
      const raw = {};
      for (const [key, control] of Object.entries(controls)) if ("value" in control) raw[key] = control.value;
      const read = readTerminal(raw);
      if (!read.body) return renderErrors(form, read.fields, (f) => "tm-" + f);
      const target = editing;
      submit.disabled = true;
      let res;
      try {
        res = await api(target ? base + "/" + encodeURIComponent(target.terminal_id) : base, {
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
        closeForm();
        drawGrid();
        return note("info", target ? "Saved" : "Added", read.body.name + (target ? " was saved." : " was added."));
      }
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        return renderErrors(form, res.body.fields, (f) => "tm-" + f);
      }
      return note("error", target ? "Not saved" : "Not added", refusedText(res));
    });
  }

  async function setActive(item, active) {
    main.querySelector("#tm-result")?.remove();
    let res;
    try {
      res = await api(base + "/" + encodeURIComponent(item.terminal_id) + (active ? "/activate" : "/deactivate"), {
        method: "POST",
        headers: { "if-match": '"' + String(item.row_version) + '"' },
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status !== 200) return note("error", active ? "Not activated" : "Not deactivated", refusedText(res));
    state = res.body;
    if (editing && editing.terminal_id === item.terminal_id) closeForm();
    drawGrid();
    return note("info", active ? "Activated" : "Deactivated",
      item.name + (active ? " is active again." : " is inactive. It is kept, and it can be activated again."));
  }

  function drawGrid() {
    const items = Array.isArray(state.terminals) ? state.terminals : [];
    if (items.length === 0) {
      gridHost.replaceChildren(h("p", { className: "tm-empty" },
        canEdit ? "No terminals yet. Choose New terminal to add the first one." : "No terminals have been added for this location."));
      return;
    }
    const table = h("table", { className: "data mt-table" });
    table.append(h("caption", { className: "sr-only" }, "Terminals"));
    const cols = ["Terminal name", "Identifier", "Type", "Processors", "Status"];
    if (canEdit) cols.push("Actions");
    const headRow = h("tr");
    for (const name of cols) headRow.append(h("th", { scope: "col" }, name));
    const thead = h("thead");
    thead.append(headRow);
    const tbody = h("tbody");
    for (const item of items) {
      const tr = h("tr", { "data-terminal-id": item.terminal_id });
      const status = h("td", { "data-label": "Status" });
      status.append(statusBadge(item.is_active === true));
      tr.append(
        h("td", { "data-label": "Terminal name" }, item.name || ""),
        h("td", { "data-label": "Identifier", className: "tm-ident" }, item.terminal_identifier || ""),
        h("td", { "data-label": "Type" }, item.terminal_type_name || ""),
        h("td", { "data-label": "Processors", className: "mt-changed" }, processorWords(item) || "None"),
        status,
      );
      if (canEdit) {
        const td = h("td", { className: "mt-actions" });
        const edit = h("button", { type: "button", className: "mt-action", "aria-label": "Edit " + item.name }, "Edit");
        edit.addEventListener("click", () => {
          main.querySelector("#tm-result")?.remove();
          openForm(item);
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

  if (canEdit) main.append(form, bar);
  else main.append(bar);
  drawGrid();
  main.append(gridHost);
}
