// Master tables (owner request 2026-12-01): simple lists a Super Admin maintains, and the
// selection of supported values for one location.
//   #/master/{list}                      add box on top, the values in a grid below
//   #/locations/{id}/supported-types     tick the values this location supports
// Nothing is deleted: Deactivate is the soft delete, and Activate brings a value back.
// Every admin role sees the lists. Only a Super Admin changes them. The server decides (can_edit in
// each GET, and every write); this page only reflects it.
// Client checks mirror LoginConfigApi.MasterTables.cs; the server is authoritative.

/** The lists, in menu order (terminal types were added with fee configuration, 2026-12-03). `one` is the word used for a single value. */
export const MASTER_LISTS = [
  { list: "transaction-types", label: "Transaction types", one: "transaction type" },
  { list: "check-types", label: "Check types", one: "check type" },
  { list: "card-types", label: "Card types", one: "card type" },
  { list: "id-types", label: "ID types", one: "ID type" },
  { list: "terminal-types", label: "Terminal types", one: "terminal type" },
  // Processors (2026-12-10) are chosen on a terminal, not ticked per location, so Supported types never lists them.
  { list: "processors", label: "Processors", one: "processor" },
];

export const MASTER_DEFAULT_HASH = "#/master/" + MASTER_LISTS[0].list;

const MSG = {
  name: "Enter a name.",
  nameLong: "Name must be 100 characters or fewer.",
  code: "Code can use letters, numbers, hyphens and underscores, up to 20 characters.",
  description: "Description must be 500 characters or fewer.",
};

/**
 * Turns what was typed into the request body, or the field errors that stop it.
 * @param {{ name?: string, code?: string, description?: string }} raw
 * @returns {{ body: { name: string, code: string|null, description: string|null } | null, fields: {field: string, code: string}[] }}
 */
export function readMasterValue(raw) {
  const fields = [];
  const name = String(raw.name ?? "").trim();
  if (!name) fields.push({ field: "name", code: MSG.name });
  else if ([...name].length > 100) fields.push({ field: "name", code: MSG.nameLong });
  const code = String(raw.code ?? "").trim();
  if (code && !/^[A-Za-z0-9_-]{1,20}$/.test(code)) fields.push({ field: "code", code: MSG.code });
  const description = String(raw.description ?? "").trim();
  if ([...description].length > 500) fields.push({ field: "description", code: MSG.description });
  if (fields.length) return { body: null, fields };
  return { body: { name, code: code || null, description: description || null }, fields };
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

function clearErrors(form) {
  form.querySelector(".error-summary")?.remove();
  for (const f of form.querySelectorAll(".has-error")) f.classList.remove("has-error");
  for (const e of form.querySelectorAll(".error-text")) e.remove();
  for (const c of form.querySelectorAll("[aria-invalid]")) c.removeAttribute("aria-invalid");
}

/** @param {(field: string) => string} controlId maps a server field name to the control's id */
function renderErrors(form, fields, controlId) {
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
    // A text box sits in a .field; a group of checkboxes is its own block.
    const fieldEl = control.closest(".field") || (control.classList.contains("st-group") ? control : null);
    if (!fieldEl) continue;
    fieldEl.classList.add("has-error");
    fieldEl.append(h("p", { className: "error-text", id: id + "-error" }, item.code));
  }
  summary.append(ul);
  form.prepend(summary);
}

function statusBadge(active) {
  return h("span", { className: "badge " + (active ? "badge--active" : "badge--inactive") }, active ? "Active" : "Inactive");
}

/**
 * One master list: #/master/{list}.
 * @param {{
 *   main: HTMLElement,
 *   api: (path: string, opts?: any) => Promise<{status: number, body?: any}>,
 *   list: string,
 *   denied: () => void,
 *   setCrumbs?: (parts: {label: string, href?: string}[]) => void,
 *   setViewOnlyChrome?: (on: boolean) => void,
 * }} ctx
 */
export async function showMasterTable(ctx) {
  const { main, api, list, denied, setCrumbs } = ctx;
  const def = MASTER_LISTS.find((l) => l.list === list);
  if (!def) return denied();
  const base = "/api/master/" + def.list;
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
  setCrumbs?.([{ label: "Master tables", href: MASTER_DEFAULT_HASH }, { label: def.label }]);

  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, def.label));
  pageHead.append(h("p", { className: "page-lead" },
    canEdit
      ? "Add a value, or change one in the list below. A value that is no longer used is deactivated, never deleted."
      : "The values available across the system."));
  main.replaceChildren(pageHead);
  if (!canEdit) main.append(banner("info", "You can view this list but not change it.", "", "banner-view-only"));

  /** The value being edited, or null while the box adds a new one. */
  let editing = null;
  let form = null;
  const controls = {};
  const gridHost = h("div", { className: "list-card mt-card" });

  function note(kind, title, text) {
    main.querySelector("#mt-result")?.remove();
    (form || gridHost).before(banner(kind, title, text, "mt-result"));
  }

  function refused(res, verb) {
    if (res.status === 404) return note("error", "Not " + verb, "That value is no longer in the list. Reload the page.");
    if (res.status === 409 && res.body?.error === "concurrency_conflict") {
      return note("error", "Not " + verb, "Someone else changed this value while you were working. Reload the page to see their change, then try again.");
    }
    return note("error", "Not " + verb, "The server refused the request.");
  }

  function setEditing(item) {
    editing = item;
    clearErrors(form);
    controls.name.value = item ? item.name || "" : "";
    controls.code.value = item ? item.code || "" : "";
    controls.description.value = item ? item.description || "" : "";
    controls.title.textContent = item ? "Change " + def.one : "Add a " + def.one;
    controls.submitText.textContent = item ? "Save changes" : "Add";
    controls.cancel.hidden = !item;
  }

  if (canEdit) {
    form = h("form", { className: "card partner-form master-form", noValidate: true });
    const sec = h("section", { className: "section", "aria-labelledby": "mt-form-title" });
    controls.title = h("h2", { className: "section-title", id: "mt-form-title" }, "Add a " + def.one);
    const grid = h("div", { className: "grid" });
    const field = (key, label, span, attrs, optional) => {
      const cid = "mt-" + key;
      const wrap = h("div", { className: "field span-" + span });
      const lab = h("label", { htmlFor: cid }, label);
      if (optional) {
        lab.append(document.createTextNode(" "));
        lab.append(h("span", { className: "optional" }, "(optional)"));
      }
      const input = h("input", { id: cid, name: key, type: "text", className: "field__input", autocomplete: "off", ...attrs });
      wrap.append(lab, input);
      grid.append(wrap);
      controls[key] = input;
    };
    field("name", "Name", 3, { maxLength: 100 }, false);
    field("code", "Code", 2, { maxLength: 20 }, true);
    field("description", "Description", 3, { maxLength: 500 }, true);
    sec.append(controls.title, grid);
    const actions = h("div", { className: "actions" });
    const submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    controls.submitText = h("span", { className: "btn-primary__press" }, "Add");
    submit.append(controls.submitText);
    controls.cancel = h("button", { type: "button", className: "button button--secondary btn-secondary", hidden: true }, "Cancel");
    controls.cancel.addEventListener("click", () => {
      main.querySelector("#mt-result")?.remove();
      setEditing(null);
    });
    actions.append(submit, controls.cancel);
    form.append(sec, actions);

    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      clearErrors(form);
      main.querySelector("#mt-result")?.remove();
      const read = readMasterValue({ name: controls.name.value, code: controls.code.value, description: controls.description.value });
      if (!read.body) return renderErrors(form, read.fields, (f) => "mt-" + f);
      const target = editing;
      submit.disabled = true;
      let res;
      try {
        res = await api(target ? base + "/" + encodeURIComponent(target.value_id) : base, {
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
        return note("info", target ? "Saved" : "Added", read.body.name + (target ? " was saved." : " was added to the list."));
      }
      if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
        return renderErrors(form, res.body.fields, (f) => "mt-" + f);
      }
      return refused(res, target ? "saved" : "added");
    });
    main.append(form);
  }

  async function setActive(item, active) {
    main.querySelector("#mt-result")?.remove();
    let res;
    try {
      res = await api(base + "/" + encodeURIComponent(item.value_id) + (active ? "/activate" : "/deactivate"), {
        method: "POST",
        headers: { "if-match": '"' + String(item.row_version) + '"' },
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status !== 200) return refused(res, active ? "activated" : "deactivated");
    state = res.body;
    if (editing && editing.value_id === item.value_id) setEditing(null);
    drawGrid();
    return note("info", active ? "Activated" : "Deactivated",
      item.name + (active ? " is active again." : " is inactive. It stays in the list and can be activated again."));
  }

  function drawGrid() {
    const items = Array.isArray(state.items) ? state.items : [];
    const table = h("table", { className: "data mt-table" });
    table.append(h("caption", { className: "sr-only" }, def.label));
    const head = h("tr");
    // Who changed a value and when stays in the database; the grid does not show it.
    const cols = ["Name", "Code", "Description", "Status"];
    if (canEdit) cols.push("Actions");
    for (const name of cols) head.append(h("th", { scope: "col" }, name));
    const thead = h("thead");
    thead.append(head);
    const tbody = h("tbody");
    if (!items.length) {
      const tr = h("tr", { className: "no-results" });
      tr.append(h("td", { colSpan: cols.length }, "No values yet."));
      tbody.append(tr);
    }
    for (const item of items) {
      const tr = h("tr", { "data-value-id": item.value_id });
      const status = h("td", { "data-label": "Status" });
      status.append(statusBadge(item.is_active === true));
      tr.append(
        h("td", { "data-label": "Name" }, item.name || ""),
        h("td", { "data-label": "Code" }, item.code || ""),
        h("td", { "data-label": "Description", className: "mt-description" }, item.description || ""),
        status,
      );
      if (canEdit) {
        const td = h("td", { className: "mt-actions" });
        const edit = h("button", { type: "button", className: "mt-action", "aria-label": "Edit " + item.name }, "Edit");
        edit.addEventListener("click", () => {
          main.querySelector("#mt-result")?.remove();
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
 * The values one location supports: #/locations/{id}/supported-types.
 * Super Admin and Partner Admin change it; Client Admin and Supervisor view it.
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
export async function showSupportedTypes(ctx) {
  const { main, api, id, denied, setCrumbs } = ctx;
  const base = "/api/orgs/locations/" + encodeURIComponent(id) + "/supported-types";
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
    { label: "Supported types" },
  ]);

  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, "Supported types"));
  pageHead.append(h("p", { className: "page-lead" }, [state.name, state.client_name].filter(Boolean).join(" · ")));
  main.replaceChildren(pageHead);

  if (!canEdit) {
    const editor = ctx.role === "Super Admin" || ctx.role === "Partner Admin";
    const why = state.status === "inactive" && editor
      ? "This location is inactive, so its supported types can't be changed."
      : "You can view this setting but not change it.";
    main.append(banner("info", why, "", "banner-view-only"));
  }

  const form = h("form", { className: "card partner-form location-options-form supported-types-form", noValidate: true });
  /** list name -> [{ value_id, box }] */
  let boxes = {};

  function drawLists() {
    for (const old of form.querySelectorAll(".section")) old.remove();
    boxes = {};
    const before = form.querySelector(".actions");
    for (const l of state.lists || []) {
      const titleId = "st-sec-" + l.list;
      const sec = h("section", { className: "section", "aria-labelledby": titleId });
      sec.append(h("h2", { className: "section-title", id: titleId }, l.label));
      const grid = h("div", { className: "grid" });
      // The summary link for a refused list lands here.
      const group = h("div", { className: "lo-checks st-group", id: "st-" + l.list, tabIndex: -1 });
      boxes[l.list] = [];
      for (const item of l.items || []) {
        const cid = "st-" + l.list + "-" + item.value_id;
        const lab = h("label", { className: "lo-check", htmlFor: cid });
        const cb = h("input", { id: cid, name: l.list, type: "checkbox", value: item.value_id });
        cb.checked = item.selected === true;
        cb.disabled = !canEdit;
        // A deactivated value stays ticked until someone unticks it; it cannot be ticked again.
        lab.append(cb, h("span", {}, item.is_active === false ? item.name + " (inactive)" : item.name));
        group.append(lab);
        boxes[l.list].push({ value_id: item.value_id, box: cb });
      }
      if (!(l.items || []).length) group.append(h("p", { className: "hint" }, "No active values in this list yet."));
      grid.append(group);
      sec.append(grid);
      if (before) before.before(sec);
      else form.append(sec);
    }
  }

  const actions = h("div", { className: "actions" });
  let submit = null;
  if (canEdit) {
    submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
    submit.append(h("span", { className: "btn-primary__press" }, "Save"));
    actions.append(submit);
  }
  actions.append(h("a", { className: "button button--secondary btn-secondary", href: "#/locations/" + id }, canEdit ? "Cancel" : "Back to location"));
  form.append(actions);
  drawLists();

  function note(kind, title, text) {
    main.querySelector("#st-result")?.remove();
    form.before(banner(kind, title, text, "st-result"));
  }

  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    if (!canEdit) return;
    clearErrors(form);
    main.querySelector("#st-result")?.remove();
    const body = {};
    for (const [name, rows] of Object.entries(boxes)) body[name] = rows.filter((r) => r.box.checked === true).map((r) => r.value_id);
    submit.disabled = true;
    let res;
    try {
      res = await api(base, {
        method: "PUT",
        headers: { "content-type": "application/json", "if-match": '"' + String(state.row_version ?? 0) + '"' },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(12000),
      });
    } catch {
      submit.disabled = false;
      return note("error", "Timed out", "The request did not finish. Nothing was confirmed.");
    }
    submit.disabled = false;
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status === 200) {
      state = res.body;
      drawLists();
      return note("info", "Saved", "Supported types for " + (state.name || "this location") + " were saved.");
    }
    if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
      return renderErrors(form, res.body.fields, (f) => "st-" + f);
    }
    if (res.status === 409 && res.body?.error === "concurrency_conflict") {
      return note("error", "Not saved", "Someone else changed these while you were editing. Reload the page to see their changes, then try again.");
    }
    if (res.status === 409 && res.body?.error === "org_inactive") {
      return note("error", "Not saved", "This location is inactive, so its supported types can't be changed.");
    }
    return note("error", "Could not save", "The server refused the request.");
  });

  main.append(form);
}

/** The small page helpers, shared with fee-config.mjs. */
export const pageKit = { h, banner, clearErrors, renderErrors, statusBadge };
