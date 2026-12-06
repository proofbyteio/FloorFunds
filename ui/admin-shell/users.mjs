// Users (#/users) and Edit user (#/users/{id}/edit).
// The list shows the users the signed-in person looks after:
//   Super Admin     everyone, Super Admins included (those are shown but not changed here).
//   Partner Admin   the Client Admins and location users of their partner.
//   Client Admin    the location users of their client.
// Filters sit above the grid: client, location (of the chosen client), kind of user, status.
// Each row can be edited, deactivated (or activated again) and deleted. Deactivate and Delete ask
// first. Roles & permissions decides how much of that a Partner Admin or Client Admin gets (screen
// key users): View shows the list, Edit adds Create user and Edit, Delete adds Deactivate, Activate
// and Delete. The list answer says which with can_edit and can_delete. A deleted user can no longer sign in and leaves the list; the row itself is kept.
// Edit user changes the first name, last name, email and, for a location user, the locations. The
// kind of user, the partner, the client and the user name stay as they were. Save asks first. A user
// who signs in with a password also has Reset password there: it makes a new temporary password,
// shown once.
// The server decides everything again (LoginConfigApi.Users.cs and the auth.*_user functions).
import { fetchAllOrgRows } from "./org-list.mjs";
import { pageKit } from "./master-table.mjs";
import { openOrgStatusDialog } from "./org-status-dialog.mjs";

const { h, banner, clearErrors, renderErrors, statusBadge } = pageKit;

export const ROLE_LABELS = {
  super_admin: "Super Admin",
  partner_admin: "Partner Admin",
  client_admin: "Client Admin",
  supervisor: "Location user",
};

/** The kinds of user this role sees in the list, top first. */
export function listedRolesFor(navRole) {
  if (navRole === "Super Admin") return ["super_admin", "partner_admin", "client_admin", "supervisor"];
  if (navRole === "Partner Admin") return ["client_admin", "supervisor"];
  if (navRole === "Client Admin") return ["supervisor"];
  return [];
}

/** "First Last", or the user name when no name is kept. */
export function displayName(user) {
  return [user?.first_name, user?.last_name].filter(Boolean).join(" ") || user?.username || "";
}

/** The query string for GET /api/users from the filter values; empty filters are left out. */
export function usersQuery(filters) {
  const qs = new URLSearchParams();
  for (const key of ["client_id", "location_id", "role", "status"]) if (filters[key]) qs.set(key, filters[key]);
  const s = qs.toString();
  return s ? "?" + s : "";
}

/** The words of the three confirmations on the list. */
export function statusCopy(action, user) {
  const who = user.username || displayName(user);
  if (action === "delete") {
    return {
      title: `Delete ${who}?`,
      body: `${who} will not be able to sign in and will no longer appear in this list. This cannot be undone here.`,
      confirmLabel: "Delete", mode: "deactivate",
    };
  }
  if (action === "deactivate") {
    return {
      title: `Deactivate ${who}?`,
      body: `${who} will be signed out and will not be able to sign in until activated again.`,
      confirmLabel: "Deactivate", mode: "deactivate",
    };
  }
  return {
    title: `Activate ${who}?`,
    body: `${who} will be able to sign in again.`,
    confirmLabel: "Activate", mode: "activate",
  };
}

function primaryLink(href, text, id) {
  const a = h("a", { href, className: "button button--primary btn-primary", id });
  a.append(h("span", { className: "btn-primary__press" }, text));
  return a;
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
export async function showUsers(ctx) {
  const { main, api, denied } = ctx;
  const roles = listedRolesFor(ctx.role || "");
  if (!roles.length) return denied();
  ctx.setViewOnlyChrome?.(false);
  ctx.setCrumbs?.([{ label: "Users" }]);

  const filters = { client_id: "", location_id: "", role: "", status: "" };
  const [first, clients, locations] = await Promise.all([
    api("/api/users"), fetchAllOrgRows(api, "clients"), fetchAllOrgRows(api, "locations"),
  ]);
  if (first.status === 401) return;
  if (first.status === 403) return denied();

  const pageHead = h("div", { className: "page-head with-action" });
  const titles = h("div");
  titles.append(h("h1", {}, "Users"), h("p", { className: "page-lead" }, "The people who sign in, and what they may reach."));
  const headActions = h("div", { className: "head-actions" });
  // What this person's role allows on the screen; the server checks each action again.
  const canEdit = first.body?.can_edit === true;
  const canDelete = first.body?.can_delete === true;
  if (canEdit) headActions.append(primaryLink("#/users/new", "Create user", "users-create"));
  pageHead.append(titles, headActions);

  const card = h("div", { className: "list-card users-card" });
  const toolbar = h("div", { className: "toolbar", role: "search" });
  function filterField(id, label, blank) {
    const field = h("div", { className: "field field--status users-filter" });
    field.append(h("label", { htmlFor: id }, label));
    const select = h("select", { id });
    select.append(h("option", { value: "" }, blank));
    field.append(select);
    toolbar.append(field);
    return select;
  }
  const clientSel = filterField("users-f-client", "Client", "All clients");
  for (const c of clients) clientSel.append(h("option", { value: c.client_id }, c.name || c.client_id));
  const locationSel = filterField("users-f-location", "Location", "All locations");
  const roleSel = filterField("users-f-role", "Role", "All roles");
  for (const r of roles) roleSel.append(h("option", { value: r }, ROLE_LABELS[r]));
  const statusSel = filterField("users-f-status", "Status", "All");
  statusSel.append(h("option", { value: "active" }, "Active"), h("option", { value: "inactive" }, "Inactive"));

  function fillLocations() {
    const rows = clientSel.value ? locations.filter((l) => l.client_id === clientSel.value) : locations;
    const keep = locationSel.value;
    locationSel.replaceChildren(h("option", { value: "" }, "All locations"));
    for (const l of rows) locationSel.append(h("option", { value: l.location_id }, l.name || l.location_id));
    locationSel.value = rows.some((l) => l.location_id === keep) ? keep : "";
  }
  fillLocations();

  const gridHost = h("div", { id: "users-grid" });
  card.append(toolbar, gridHost);
  main.replaceChildren(pageHead, card);

  // Said once after a row changes, e.g. "Deactivated".
  const flash = sessionStorage.getItem("users-flash");
  if (flash) {
    sessionStorage.removeItem("users-flash");
    try {
      const f = JSON.parse(flash);
      card.before(banner("info", f.title, f.text, "users-result"));
    } catch { /* nothing to say */ }
  }
  function note(kind, title, text) {
    main.querySelector("#users-result")?.remove();
    card.before(banner(kind, title, text, "users-result"));
  }

  let seq = 0;
  async function load() {
    const mine = ++seq;
    filters.client_id = clientSel.value;
    filters.location_id = locationSel.value;
    filters.role = roleSel.value;
    filters.status = statusSel.value;
    const res = await api("/api/users" + usersQuery(filters));
    if (mine !== seq) return;
    if (res.status === 401) return;
    if (res.status === 403) return denied();
    if (res.status !== 200) return note("error", "Could not load the users", "The server refused the request.");
    draw(res.body?.items);
  }

  async function act(user, action) {
    const copy = statusCopy(action, user);
    openOrgStatusDialog({
      ...copy,
      onConfirm: async () => {
        const res = await api("/api/users/" + encodeURIComponent(user.user_id) + "/" + action, { method: "POST" });
        if (res.status === 401) return;
        if (res.status === 403) return denied();
        if (res.status !== 200) {
          note("error", "Could not change the user", "The server refused the request.");
          return;
        }
        const who = user.username || displayName(user);
        note("info", action === "delete" ? "Deleted" : action === "deactivate" ? "Deactivated" : "Activated",
          action === "delete" ? who + " can no longer sign in and has left this list."
            : action === "deactivate" ? who + " cannot sign in. The user stays in the list and can be activated again."
            : who + " can sign in again.");
        await load();
      },
    });
  }

  function draw(list) {
    const items = Array.isArray(list) ? list : [];
    const table = h("table", { className: "data mt-table users-table", id: "users-table" });
    table.append(h("caption", { className: "sr-only" }, "Users"));
    const head = h("tr");
    const cols = ["User name", "Name", "Role", "Status"];
    if (canEdit || canDelete) cols.push("Actions");
    for (const name of cols) head.append(h("th", { scope: "col", className: name === "Actions" ? "users-actions-h" : undefined }, name));
    const thead = h("thead");
    thead.append(head);
    const tbody = h("tbody");
    if (!items.length) {
      const tr = h("tr", { className: "no-results" });
      const filtered = Object.values(filters).some(Boolean);
      tr.append(h("td", { colSpan: cols.length },
        filtered ? "No users match these filters." : canEdit ? "No users yet. Choose Create user to add one." : "No users yet."));
      tbody.append(tr);
    }
    for (const u of items) {
      const tr = h("tr", { "data-user-id": u.user_id });
      const status = h("td", { "data-label": "Status" });
      status.append(statusBadge(u.status === "active"));
      tr.append(
        h("td", { "data-label": "User name", className: "users-username" }, u.username || ""),
        h("td", { "data-label": "Name" }, [u.first_name, u.last_name].filter(Boolean).join(" ")),
        h("td", { "data-label": "Role" }, ROLE_LABELS[u.role] || u.role || ""),
        status,
      );
      const td = h("td", { className: "mt-actions" });
      if (u.can_manage === true) {
        const active = u.status === "active";
        const edit = h("a", { className: "mt-action", href: "#/users/" + u.user_id + "/edit", "aria-label": "Edit " + u.username }, "Edit");
        const toggle = h("button", { type: "button", className: "mt-action", "aria-label": (active ? "Deactivate " : "Activate ") + u.username },
          active ? "Deactivate" : "Activate");
        toggle.addEventListener("click", () => act(u, active ? "deactivate" : "activate"));
        const del = h("button", { type: "button", className: "mt-action mt-action--danger", "aria-label": "Delete " + u.username }, "Delete");
        del.addEventListener("click", () => act(u, "delete"));
        if (canEdit) td.append(edit);
        if (canDelete) td.append(toggle, del);
      }
      if (canEdit || canDelete) tr.append(td);
      tbody.append(tr);
    }
    table.append(thead, tbody);
    gridHost.replaceChildren(table);
  }

  clientSel.addEventListener("change", () => { fillLocations(); void load(); });
  for (const s of [locationSel, roleSel, statusSel]) s.addEventListener("change", () => void load());

  if (first.status !== 200) note("error", "Could not load the users", "The server refused the request.");
  draw(first.body?.items);
}

const EDIT_CONTROL = { first_name: "eu-first-name", last_name: "eu-last-name", email: "eu-email", location_ids: "eu-locations" };

/**
 * @param {{
 *   main: HTMLElement,
 *   api: (path: string, opts?: any) => Promise<{status: number, body?: any}>,
 *   id: string,
 *   denied: () => void,
 *   setCrumbs?: (parts: {label: string, href?: string}[]) => void,
 *   setViewOnlyChrome?: (on: boolean) => void,
 * }} ctx
 */
export async function showEditUser(ctx) {
  const { main, api, denied, id } = ctx;
  const base = "/api/users/" + encodeURIComponent(id);
  const got = await api(base);
  if (got.status === 401) return;
  if (got.status === 403) return denied();
  if (got.status !== 200 || got.body?.can_manage !== true) {
    ctx.setCrumbs?.([{ label: "Users", href: "#/users" }, { label: "Edit user" }]);
    main.replaceChildren(h("h1", {}, "Not found"), h("p", {}, "That user is not available."));
    return;
  }
  let user = got.body;
  ctx.setViewOnlyChrome?.(false);
  ctx.setCrumbs?.([{ label: "Users", href: "#/users" }, { label: user.username || "Edit user" }]);
  const isLocationUser = user.role === "supervisor";
  const locations = isLocationUser ? (await fetchAllOrgRows(api, "locations")).filter((l) => l.client_id === user.client_id) : [];

  const pageHead = h("div", { className: "page-head" });
  pageHead.append(h("h1", {}, "Edit user"), h("p", { className: "page-lead" }, "Change the name, the email and the locations. The rest stays as it was."));

  const form = h("form", { className: "card partner-form location-options-form create-user-form edit-user-form", noValidate: true });

  const sec = h("section", { className: "section", "aria-labelledby": "eu-sec-who" });
  sec.append(h("h2", { className: "section-title", id: "eu-sec-who" }, "Who and where"));
  const grid = h("div", { className: "grid" });
  sec.append(grid);
  form.append(sec);
  function fixed(idSuffix, label, value, span) {
    const field = h("div", { className: "field span-" + span });
    field.append(h("label", { htmlFor: "eu-" + idSuffix }, label));
    field.append(h("input", { id: "eu-" + idSuffix, type: "text", className: "field__input", value: value || "", disabled: true }));
    grid.append(field);
  }
  fixed("username", "User name", user.username, 4);
  fixed("role", "Kind of user", ROLE_LABELS[user.role] || user.role, 4);
  if (user.partner_name) fixed("partner", "Partner", user.partner_name, 4);
  if (user.client_name) fixed("client", "Client", user.client_name, 4);
  const statusField = h("div", { className: "field span-4" });
  statusField.append(h("span", { className: "field__label" }, "Status"));
  const statusValue = h("div", { className: "eu-status", id: "eu-status" });
  statusValue.append(statusBadge(user.status === "active"));
  statusField.append(statusValue);
  grid.append(statusField);

  const locBox = h("div", { className: "lo-checks cu-locations", id: "eu-locations", role: "group", "aria-labelledby": "eu-locations-label", tabIndex: 0 });
  if (isLocationUser) {
    const locField = h("div", { className: "field span-8" });
    locField.append(h("span", { className: "field__label", id: "eu-locations-label" }, "Locations"));
    const held = new Set((user.locations || []).map((l) => l.location_id));
    // A location the user holds that is no longer in the active list still shows, so it is not dropped by accident.
    const rows = [...locations];
    for (const l of user.locations || []) if (!rows.some((r) => r.location_id === l.location_id)) rows.push(l);
    for (const l of rows) {
      const cid = "eu-loc-" + l.location_id;
      const lab = h("label", { className: "lo-check", htmlFor: cid });
      lab.append(h("input", { id: cid, type: "checkbox", name: "location_ids", value: l.location_id, checked: held.has(l.location_id) }),
        h("span", {}, l.name || l.location_id));
      locBox.append(lab);
    }
    locField.append(locBox, h("p", { className: "hint" }, "Select one or more. They must sign in the same way this user does."));
    grid.append(locField);
  }

  const secP = h("section", { className: "section", "aria-labelledby": "eu-sec-person" });
  secP.append(h("h2", { className: "section-title", id: "eu-sec-person" }, "Person"));
  const gridP = h("div", { className: "grid" });
  secP.append(gridP);
  form.append(secP);
  function textField(cid, name, label, span, value, attrs, hint) {
    const field = h("div", { className: "field span-" + span });
    field.append(h("label", { htmlFor: cid }, label));
    const input = h("input", { id: cid, name, type: "text", className: "field__input", autocomplete: "off", spellcheck: false, value: value || "", ...attrs });
    field.append(input);
    if (hint) {
      field.append(h("p", { className: "hint", id: cid + "-hint" }, hint));
      input.setAttribute("aria-describedby", cid + "-hint");
    }
    gridP.append(field);
    return input;
  }
  const firstName = textField("eu-first-name", "first_name", "First name", 4, user.first_name, { maxLength: 50 });
  const lastName = textField("eu-last-name", "last_name", "Last name", 4, user.last_name, { maxLength: 50 });
  const entra = user.method === "entra";
  const email = textField("eu-email", "email", "Email", 6, user.email, {
    maxLength: 254, inputMode: "email", autocapitalize: "none",
    // Once the Microsoft account has signed in, the address is the account: it no longer changes here.
    disabled: entra && user.microsoft_linked === true,
  }, entra
    ? (user.microsoft_linked ? "The Microsoft account this person signs in with. It is fixed once they have signed in."
      : "The address the person signs in to Microsoft with. It must match their Microsoft account.")
    : "Where the person can be reached.");

  const actions = h("div", { className: "actions" });
  const submit = h("button", { type: "submit", className: "button button--primary btn-primary", id: "eu-save" });
  submit.append(h("span", { className: "btn-primary__press" }, "Save"));
  const cancel = h("a", { href: "#/users", className: "button button--secondary btn-secondary", id: "eu-cancel" }, "Cancel");
  actions.append(submit, cancel);
  form.append(actions);

  // Reset password: only for a user who signs in with a password.
  const resetCard = h("section", { className: "card edit-user-reset", id: "eu-reset-card", "aria-labelledby": "eu-reset-title" });
  resetCard.append(h("h2", { className: "section-title", id: "eu-reset-title" }, "Password"));
  if (entra) {
    resetCard.append(h("p", { className: "hint" }, "This person signs in with Microsoft. No password is kept here."));
  } else {
    resetCard.append(h("p", { className: "hint" },
      "Gives the person a new temporary password, shown once. Their old password and authenticator stop working, and they are signed out."));
    const reset = h("button", { type: "button", className: "button button--secondary btn-secondary", id: "eu-reset" }, "Reset password");
    reset.addEventListener("click", () => {
      openOrgStatusDialog({
        title: `Reset the password of ${user.username}?`,
        body: "A new temporary password is made and shown once. The old password stops working straight away.",
        confirmLabel: "Reset password", mode: "deactivate",
        onConfirm: async () => {
          main.querySelector("#eu-result")?.remove();
          main.querySelector("#eu-reset-done")?.remove();
          const res = await api(base + "/reset-password", { method: "POST" });
          if (res.status === 401) return;
          if (res.status === 403) return denied();
          if (res.status !== 200) return note("error", "Could not reset the password", "The server refused the request.");
          const card = h("section", { className: "card create-user-result", id: "eu-reset-done", "aria-labelledby": "eu-reset-done-title" });
          card.append(h("h2", { className: "section-title", id: "eu-reset-done-title" }, "Password reset"));
          const dl = h("dl", { className: "create-user-result__list" });
          dl.append(h("dt", {}, "User name"), h("dd", { id: "eu-reset-username" }, res.body.username),
            h("dt", {}, "Temporary password"), h("dd", { id: "eu-reset-password" }, res.body.temporary_password),
            h("dt", {}, "Valid for"), h("dd", {}, res.body.valid_hours + " hours"));
          card.append(dl, h("p", { className: "hint" },
            "This password is shown once and is not stored. Pass it on in person or by phone. At the next sign-in the person chooses their own password."));
          form.before(card);
          card.scrollIntoView?.({ block: "start" });
        },
      });
    });
    resetCard.append(reset);
  }

  function note(kind, title, text) {
    main.querySelector("#eu-result")?.remove();
    form.before(banner(kind, title, text, "eu-result"));
  }

  form.addEventListener("submit", (ev) => {
    ev.preventDefault();
    clearErrors(form);
    main.querySelector("#eu-result")?.remove();
    const body = { first_name: firstName.value.trim(), last_name: lastName.value.trim(), email: email.value.trim() };
    const fields = [];
    if (!body.first_name) fields.push({ field: "first_name", code: "Enter a first name of up to 50 characters." });
    if (!body.last_name) fields.push({ field: "last_name", code: "Enter a last name of up to 50 characters." });
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(body.email)) fields.push({ field: "email", code: "Enter an email address, like name@example.com." });
    if (isLocationUser) {
      body.location_ids = [...locBox.querySelectorAll("input[type=checkbox]")].filter((c) => c.checked).map((c) => c.value);
      if (!body.location_ids.length) fields.push({ field: "location_ids", code: "Select at least one location." });
    }
    if (fields.length) return renderErrors(form, fields, (f) => EDIT_CONTROL[f] || "eu-first-name");

    openOrgStatusDialog({
      title: `Save the changes to ${user.username}?`,
      body: isLocationUser
        ? "The name, the email and the locations are replaced with what is on this page."
        : "The name and the email are replaced with what is on this page.",
      confirmLabel: "Save", mode: "activate",
      onConfirm: async () => {
        let res;
        try {
          res = await api(base, {
            method: "PUT",
            headers: { "content-type": "application/json" },
            body: JSON.stringify(body),
            signal: AbortSignal.timeout(20000),
          });
        } catch {
          return note("error", "Timed out", "The request did not finish. Open the user again to see what was saved.");
        }
        if (res.status === 401) return;
        if (res.status === 403) return denied();
        if (res.status === 422 && Array.isArray(res.body?.fields) && res.body.fields.length) {
          return renderErrors(form, res.body.fields, (f) => EDIT_CONTROL[f] || "eu-first-name");
        }
        if (res.status !== 200) return note("error", "Could not save the user", "The server refused the request.");
        user = res.body;
        note("info", "Saved", (user.username || "The user") + " has been updated.");
      },
    });
  });

  main.replaceChildren(pageHead, form, resetCard);
}
