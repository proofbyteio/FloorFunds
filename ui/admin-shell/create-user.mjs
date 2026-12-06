// Create user (#/users/new). Pick the kind of user, then work down: partner, client, locations.
//   Partner Admin   a partner.                       Created by a Super Admin.
//   Client Admin    a partner, then a client.        Created by a Super Admin or the Partner Admin.
//   Location user   a partner, a client, and one or more of its locations.
//                                                    Created by those two or the Client Admin.
// Partner and Client Admins always sign in with a user name and password. A location user signs in
// the way the chosen locations are set up on their Location options page (database or Microsoft
// Entra); the locations chosen must all agree.
// Every user has a first name, a last name and an email. For Entra locations the email is also the
// person's Microsoft account.
// Nobody types a password here: the server makes a temporary one and this page shows it once.
// The server decides everything again (LoginConfigApi.SignInRules.cs, auth.create_user_login).
import { fetchAllOrgRows } from "./org-list.mjs";

export const ROLE_CHOICES = [
  { role: "partner_admin", label: "Partner Admin", by: ["Super Admin"] },
  { role: "client_admin", label: "Client Admin", by: ["Super Admin", "Partner Admin"] },
  { role: "supervisor", label: "Location user", by: ["Super Admin", "Partner Admin", "Client Admin"] },
];

export const USERNAME_MESSAGE = "Enter a user name of 3 to 64 characters: lower-case letters, numbers, and . _ @ -";
export const EMAIL_MESSAGE = "Enter an email address, like name@example.com.";
export const FIRST_NAME_MESSAGE = "Enter a first name of up to 50 characters.";
export const LAST_NAME_MESSAGE = "Enter a last name of up to 50 characters.";
export const MIXED_MESSAGE = "These locations sign in different ways. Choose locations that all use the database, or all use the same Entra tenant.";

/** The kinds of user this role may create. */
export function rolesFor(navRole) {
  return ROLE_CHOICES.filter((c) => c.by.includes(navRole));
}

/**
 * How the chosen locations sign in. `methods` maps a location id to { method, entra_tenant_id }.
 * @returns {{ method: "database" | "entra", tenant: string|null } | { mixed: true } | null} null when nothing is chosen
 */
export function methodOf(locationIds, methods) {
  const seen = new Set();
  let first = null;
  for (const id of locationIds) {
    const m = methods[id] || { method: "database", entra_tenant_id: null };
    const key = m.method === "entra" ? "entra:" + m.entra_tenant_id : "database";
    seen.add(key);
    first ??= { method: m.method === "entra" ? "entra" : "database", tenant: m.method === "entra" ? m.entra_tenant_id : null };
  }
  if (seen.size === 0) return null;
  return seen.size === 1 ? first : { mixed: true };
}

/**
 * Turns the form as filled in into the POST body, or the field errors that stop it.
 * @returns {{ body: object | null, fields: {field: string, code: string}[] }}
 */
export function readCreateUser(raw, methods) {
  const fields = [];
  const body = { role: raw.role };
  if (!ROLE_CHOICES.some((c) => c.role === raw.role)) return { body: null, fields: [{ field: "role", code: "Choose the kind of user." }] };
  if (!raw.partner_id) fields.push({ field: "partner_id", code: "Select a partner." });
  if (raw.role === "partner_admin") body.partner_id = raw.partner_id;
  else {
    if (!raw.client_id) fields.push({ field: "client_id", code: "Select a client." });
    body.client_id = raw.client_id;
  }
  let method = { method: "database", tenant: null };
  if (raw.role === "supervisor") {
    const ids = raw.location_ids || [];
    if (!ids.length) fields.push({ field: "location_ids", code: "Select at least one location." });
    else {
      const m = methodOf(ids, methods || {});
      if (m?.mixed) fields.push({ field: "location_ids", code: MIXED_MESSAGE });
      else method = m;
    }
    body.location_ids = ids;
  }
  const first = String(raw.first_name ?? "").trim().replace(/\s+/g, " ");
  const last = String(raw.last_name ?? "").trim().replace(/\s+/g, " ");
  if (first.length < 1 || first.length > 50) fields.push({ field: "first_name", code: FIRST_NAME_MESSAGE });
  if (last.length < 1 || last.length > 50) fields.push({ field: "last_name", code: LAST_NAME_MESSAGE });
  body.first_name = first;
  body.last_name = last;
  const email = String(raw.email ?? "").trim().toLowerCase();
  if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email) || email.length > 254) fields.push({ field: "email", code: EMAIL_MESSAGE });
  body.email = email;
  // A user name only where the database signs the person in; with Entra the Microsoft account does.
  if (method.method !== "entra") {
    const name = String(raw.username ?? "").trim().toLowerCase();
    if (!/^[a-z0-9][a-z0-9._@-]{2,63}$/.test(name)) fields.push({ field: "username", code: USERNAME_MESSAGE });
    body.username = name;
  }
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

const CONTROL = {
  role: "cu-role", partner_id: "cu-partner", client_id: "cu-client", location_ids: "cu-locations",
  first_name: "cu-first-name", last_name: "cu-last-name", username: "cu-username", email: "cu-email",
};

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
    const id = CONTROL[item.field] || "cu-role";
    const control = form.querySelector("#" + id);
    const li = h("li");
    li.append(h("a", { href: "#" + id }, item.code));
    ul.append(li);
    const fieldEl = control?.closest(".field");
    if (!fieldEl) continue;
    if (control.tagName !== "DIV") control.setAttribute("aria-invalid", "true");
    fieldEl.classList.add("has-error");
    fieldEl.append(h("p", { className: "error-text" }, item.code));
  }
  summary.append(ul);
  form.prepend(summary);
}

/**
 * @param {{
 *   main: HTMLElement,
 *   api: (path: string, opts?: any) => Promise<{status: number, body?: any}>,
 *   denied: () => void,
 *   setCrumbs?: (parts: {label: string, href?: string}[]) => void,
 *   setViewOnlyChrome?: (on: boolean) => void,
 *   role?: string,
 * }} ctx
 */
export async function showCreateUser(ctx) {
  const { main, api, denied } = ctx;
  const choices = rolesFor(ctx.role || "");
  if (!choices.length) return denied();
  ctx.setViewOnlyChrome?.(false);
  ctx.setCrumbs?.([{ label: "Users", href: "#/users" }, { label: "Create user" }]);

  // What this person may see decides the lists; the server checks the choice again on save.
  const [partners, clients, locations] = await Promise.all([
    fetchAllOrgRows(api, "partners"), fetchAllOrgRows(api, "clients"), fetchAllOrgRows(api, "locations"),
  ]);
  const methods = {};

  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, "Create user"), h("p", { className: "page-lead" }, "Choose the kind of user, then where they work."));
  main.replaceChildren(pageHead);

  const form = h("form", { className: "card partner-form location-options-form create-user-form", noValidate: true });
  const sec = h("section", { className: "section", "aria-labelledby": "cu-sec-who" });
  sec.append(h("h2", { className: "section-title", id: "cu-sec-who" }, "Who and where"));
  const grid = h("div", { className: "grid" });
  sec.append(grid);
  form.append(sec);

  function selectField(id, name, label, span) {
    const field = h("div", { className: "field span-" + span });
    field.append(h("label", { htmlFor: id }, label));
    const select = h("select", { id, name, className: "field__input" });
    field.append(select);
    grid.append(field);
    return { field, select };
  }
  function fill(select, rows, idKey, blank) {
    select.replaceChildren(h("option", { value: "" }, blank));
    for (const r of rows) select.append(h("option", { value: r[idKey] }, r.name || r[idKey]));
    // One choice needs no choosing.
    if (rows.length === 1) select.value = rows[0][idKey];
  }

  const role = selectField("cu-role", "role", "Kind of user", 4);
  for (const c of choices) role.select.append(h("option", { value: c.role }, c.label));
  const partner = selectField("cu-partner", "partner_id", "Partner", 4);
  const client = selectField("cu-client", "client_id", "Client", 4);

  const locField = h("div", { className: "field span-8" });
  locField.append(h("span", { className: "field__label", id: "cu-locations-label" }, "Locations"));
  // A box that scrolls, so a client with many locations does not push the rest of the form away.
  const locBox = h("div", { className: "lo-checks cu-locations", id: "cu-locations", role: "group", "aria-labelledby": "cu-locations-label", tabIndex: 0 });
  const locHint = h("p", { className: "hint", id: "cu-locations-hint" }, "Select one or more. They must all sign in the same way.");
  locField.append(locBox, locHint);
  grid.append(locField);

  const secP = h("section", { className: "section", "aria-labelledby": "cu-sec-person" });
  secP.append(h("h2", { className: "section-title", id: "cu-sec-person" }, "Person"));
  const gridP = h("div", { className: "grid" });
  secP.append(gridP);
  form.append(secP);
  function textField(id, name, label, span, attrs, hint) {
    const field = h("div", { className: "field span-" + span });
    field.append(h("label", { htmlFor: id }, label));
    const input = h("input", { id, name, type: "text", className: "field__input", autocomplete: "off", spellcheck: false, ...attrs });
    field.append(input);
    if (hint) {
      field.append(h("p", { className: "hint", id: id + "-hint" }, hint));
      input.setAttribute("aria-describedby", id + "-hint");
    }
    gridP.append(field);
    return { field, input, hint: field.querySelector(".hint") };
  }
  const firstName = textField("cu-first-name", "first_name", "First name", 4, { maxLength: 50 }).input;
  const lastName = textField("cu-last-name", "last_name", "Last name", 4, { maxLength: 50 }).input;
  const emailBox = textField("cu-email", "email", "Email", 6, { maxLength: 254, inputMode: "email", autocapitalize: "none" }, "Where the person can be reached.");
  const email = emailBox.input;

  const sec2 = h("section", { className: "section", "aria-labelledby": "cu-sec-signin" });
  sec2.append(h("h2", { className: "section-title", id: "cu-sec-signin" }, "Sign-in"));
  const grid2 = h("div", { className: "grid" });
  sec2.append(grid2);
  form.append(sec2);
  const how = h("p", { className: "hint lo-note", id: "cu-how" });
  grid2.append(how);

  const userField = h("div", { className: "field span-4" });
  userField.append(h("label", { htmlFor: "cu-username" }, "User name"));
  const username = h("input", { id: "cu-username", name: "username", type: "text", className: "field__input", autocomplete: "off", maxLength: 64, autocapitalize: "none", spellcheck: false });
  userField.append(username, h("p", { className: "hint", id: "cu-username-hint" }, "3 to 64 characters: lower-case letters, numbers, and . _ @ -"));
  username.setAttribute("aria-describedby", "cu-username-hint");
  grid2.append(userField);

  const actions = h("div", { className: "actions" });
  const submit = h("button", { type: "submit", className: "button button--primary btn-primary" });
  submit.append(h("span", { className: "btn-primary__press" }, "Create user"));
  actions.append(submit);
  form.append(actions);

  const chosenLocations = () => [...locBox.querySelectorAll("input[type=checkbox]")].filter((c) => c.checked).map((c) => c.value);

  function showSignIn() {
    const kind = role.select.value;
    let m = { method: "database", tenant: null };
    if (kind === "supervisor") m = methodOf(chosenLocations(), methods) || { pending: true };
    const entra = m.method === "entra";
    userField.hidden = entra || m.mixed === true;
    emailBox.hint.textContent = entra
      ? "The address the person signs in to Microsoft with. It must match their Microsoft account."
      : "Where the person can be reached.";
    how.textContent = m.mixed ? MIXED_MESSAGE
      : m.pending ? "Choose locations first. The locations decide how this person signs in."
      : entra ? "These locations use Microsoft Entra. The person signs in with the Microsoft account of the email above; no password is kept here."
      : kind === "supervisor"
        ? "These locations use a user name and password. A temporary password is shown after you create the user."
        : "Signs in with a user name and password, and an authenticator app. A temporary password is shown after you create the user.";
  }

  async function showLocations() {
    locField.hidden = role.select.value !== "supervisor";
    locBox.replaceChildren();
    const rows = locField.hidden || !client.select.value ? [] : locations.filter((l) => l.client_id === client.select.value);
    if (!locField.hidden && !rows.length) locBox.append(h("p", { className: "hint" }, client.select.value ? "This client has no active locations." : "Select a client first."));
    for (const l of rows) {
      const id = "cu-loc-" + l.location_id;
      const lab = h("label", { className: "lo-check", htmlFor: id });
      const cb = h("input", { id, type: "checkbox", name: "location_ids", value: l.location_id });
      cb.addEventListener("change", showSignIn);
      const text = h("span", {}, l.name || l.location_id);
      lab.append(cb, text);
      locBox.append(lab);
      // How each location signs in, shown beside its name. Unread ones count as the database; the server checks again.
      if (!methods[l.location_id]) {
        const res = await api("/api/orgs/locations/" + encodeURIComponent(l.location_id) + "/sign-in-rules");
        methods[l.location_id] = res.status === 200 ? { method: res.body.method, entra_tenant_id: res.body.entra_tenant_id } : { method: "database", entra_tenant_id: null };
      }
      text.textContent = (l.name || l.location_id) + (methods[l.location_id].method === "entra" ? " (Microsoft Entra)" : " (user name and password)");
    }
    showSignIn();
  }
  function showClients() {
    client.field.hidden = role.select.value === "partner_admin";
    fill(client.select, partner.select.value ? clients.filter((c) => c.partner_id === partner.select.value) : [], "client_id", partner.select.value ? "Select a client" : "Select a partner first");
    return showLocations();
  }
  fill(partner.select, partners, "partner_id", "Select a partner");
  role.select.addEventListener("change", showClients);
  partner.select.addEventListener("change", showClients);
  client.select.addEventListener("change", showLocations);
  await showClients();

  function note(kind, title, text) {
    main.querySelector("#cu-result")?.remove();
    form.before(banner(kind, title, text, "cu-result"));
  }

  form.addEventListener("submit", async (ev) => {
    ev.preventDefault();
    clearErrors(form);
    main.querySelector("#cu-result")?.remove();
    main.querySelector("#cu-created")?.remove();
    const read = readCreateUser({
      role: role.select.value, partner_id: partner.select.value, client_id: client.select.value,
      location_ids: chosenLocations(), username: username.value, email: email.value,
      first_name: firstName.value, last_name: lastName.value,
    }, methods);
    if (!read.body) return renderErrors(form, read.fields);
    submit.disabled = true;
    let res;
    try {
      res = await api("/api/users", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify(read.body),
        signal: AbortSignal.timeout(20000),
      });
    } catch {
      submit.disabled = false;
      return note("error", "Timed out", "The request did not finish. Check whether the user exists before trying again.");
    }
    submit.disabled = false;
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) return renderErrors(form, res.body.fields);
    if (res.status !== 201) return note("error", "Could not create the user", "The server refused the request.");

    const made = res.body;
    const card = h("section", { className: "card create-user-result", id: "cu-created", "aria-labelledby": "cu-created-title" });
    card.append(h("h2", { className: "section-title", id: "cu-created-title" }, "User created"));
    const dl = h("dl", { className: "create-user-result__list" });
    const row = (k, v, id) => { dl.append(h("dt", {}, k), h("dd", { id }, v)); };
    row("Name", [made.first_name, made.last_name].filter(Boolean).join(" "), "cu-made-name");
    row("Kind of user", ROLE_CHOICES.find((c) => c.role === made.role)?.label || made.role);
    row("Email", made.email, "cu-made-email");
    if (made.method === "database") {
      row("User name", made.username, "cu-made-username");
      row("Temporary password", made.temporary_password, "cu-made-password");
      row("Valid for", made.valid_hours + " hours");
      card.append(dl, h("p", { className: "hint" },
        "This password is shown once and is not stored. Pass it on in person or by phone. At the first sign-in the person chooses their own password."));
    } else {
      card.append(dl, h("p", { className: "hint" }, "The person chooses Sign in with Microsoft and uses the Microsoft account of this email. Nothing needs to be passed on."));
    }
    form.before(card);
    username.value = "";
    email.value = "";
    firstName.value = "";
    lastName.value = "";
    for (const c of locBox.querySelectorAll("input[type=checkbox]")) c.checked = false;
    showSignIn();
    card.scrollIntoView?.({ block: "start" });
  });

  main.append(form);
}
