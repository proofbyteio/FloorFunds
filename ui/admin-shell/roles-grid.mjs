// DEC-390 / DEC-417: Super Admin Roles & permissions grid (PROVISIONAL UX).
// No Assign roles page (HOLD DEC-454). Release check is a separate screen (DEC-432).
import { roleNameTakenMessage } from "./role-name-taken.mjs";
import { OPEN_ITEMS } from "./open-items.mjs";

const LEVEL_LABELS = ["None", "View", "Edit", "Delete"];
/** DEC-469 / r5: column index 1=View, 2=Edit, 3=Delete → stored integer level. */
const PERM_COLS = [
  { col: 1, name: "View", hint: "Sees the screen" },
  { col: 2, name: "Edit", hint: "Includes View and Create" },
  { col: 3, name: "Delete", hint: "Deactivate & Activate · includes Edit + View" },
];

/**
 * DEC-469 / DEC-471 tick → level (same integers as the old select).
 * Ticking Edit implies View (DEC-349); Delete implies Edit+View (DEC-350).
 * Unticking Edit or Delete leaves lower boxes ticked (OQ-7).
 * DEC-471: unticking View also clears Edit and Delete → level 0. View stays
 * clickable even when Edit/Delete are on (not an "included" disabled box).
 * @param {number} cur
 * @param {number} col 1|2|3
 * @param {boolean} turningOn
 */
function nextLevelFromTick(cur, col, turningOn) {
  if (turningOn) return Math.max(cur, col);
  // DEC-471: View off → no access on that screen.
  if (col === 1) return 0;
  // Untick Edit (2) → View (1); untick Delete (3) → Edit (2) (OQ-7).
  if (cur === col) return col - 1;
  return cur;
}


function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  if (props && typeof props === "object" && !(props instanceof Node) && typeof props !== "string") {
    for (const [k, v] of Object.entries(props)) {
      if (v == null || v === false) continue;
      if (k === "className") el.className = v;
      else if (k === "text") el.textContent = v;
      else if (k.startsWith("on") && typeof v === "function") el.addEventListener(k.slice(2).toLowerCase(), v);
      else if (k === "dataset") Object.assign(el.dataset, v);
      else el.setAttribute(k, v === true ? "" : String(v));
    }
    for (const kid of kids) append(el, kid);
  } else {
    append(el, props);
    for (const kid of kids) append(el, kid);
  }
  return el;
}

function append(el, kid) {
  if (kid == null || kid === false) return;
  if (typeof kid === "string" || typeof kid === "number") el.append(document.createTextNode(String(kid)));
  else el.append(kid);
}

function screenLabel(key) {
  return ({
    home: "Home",
    partners: "Partners",
    my_partner: "My partner",
    clients: "Clients",
    my_client: "My client",
    locations: "Locations",
    catalog: "Catalog",
    sign_in_config: "Sign-in configuration",
    location_options: "Location options",
    users: "Users",
    fees: "Fees",
    dynamic_pricing: "Dynamic pricing",
    terminals: "Terminals",
  })[key] || key;
}

/**
 * DEC-465 / UX.md §1e: map every roles-grid refusal code to a plain message.
 * Never surface res.body.error raw. {Role}/{N} filled by the caller.
 * @param {string|undefined|null} code
 * @param {{ roleName?: string, holderCount?: number, existingName?: string }} ctx
 */
export function roleRefusalMessage(code, ctx = {}) {
  const role = (ctx.roleName && String(ctx.roleName).trim()) || "this role";
  const n = Number.isFinite(ctx.holderCount) ? ctx.holderCount : 0;
  const key = (code == null ? "" : String(code)).trim();
  switch (key) {
    case "name_taken":
      // DEC-480 / DEC-483: use EXISTING stored name when the API (or UI pre-check) supplies it.
      return roleNameTakenMessage(ctx.existingName != null ? ctx.existingName : role);
    case "stronger_than_pa":
      // DEC-648..651: exact owner wording.
      return "A role cannot have more access than Partner Admin.";
    case "deactivate_children":
      return "Your changes weren't saved because they break a rule. Partners or Clients have Delete, but Locations doesn't. Deactivating a partner also deactivates its clients and locations, so Delete there needs Delete on Locations too.";
    case "reason_length":
      // DEC-648..651
      return "Please enter a reason of at least 10 characters.";
    case "name_length":
      return "Enter a role name of 2 to 100 characters.";
    case "version_conflict":
      return `Someone else changed ${role} while you were editing. Reload to see their changes, then try again.`;
    case "holds_role":
    case "sa_locked":
      // §1e → self-held note from §1d final wording (refusal path only).
      return `You hold ${role}, so you can't change its access, rename it or deactivate it. Ask another Super Admin to remove it from you first.`;
    case "built_in_fixed":
      return "Built-in roles can't be renamed or deactivated.";
    case "has_holders":
      // DEC-507: "1 person" when n===1; "N people" when n>1. Zero case is unused here (has_holders).
      return `${role} can't be deactivated yet. ${n === 1 ? "1 person" : `${n} people`} still ${n === 1 ? "has" : "have"} this role. Move them to another role first, then deactivate it.`;
    case "role_inactive":
      return `${role} is deactivated. Activate it before changing its access.`;
    case "level_above_max":
      // DEC-648..651
      return "Please choose a valid permission level for every row.";
    case "location_options_edit_pa_only":
      // DEC-720: Edit on Location options is Super Admin and Partner Admin only.
      return "Only Partner Admin can have Edit on Location options.";
    case "users_admin_roles_only":
      return "Only Partner Admin and Client Admin can have access to Users.";
    case "fees_edit_admin_roles_only":
      return "Only Partner Admin and Client Admin can have Edit or Delete on Fees, Dynamic pricing and Terminals.";
    case "bad_levels":
    case "unknown_screen":
    case "bad_role_id":
    case "invalid":
      return "This change couldn't be saved. Reload the page and try again.";
    case "not_found":
      return `${role} no longer exists. Reload the page.`;
    case "forbidden":
      return "Only a Super Admin can change roles.";
    default:
      // anything else: raw Postgres text, 500s, body_too_large, invalid_json, *_required, …
      return "Your changes weren't saved. Try again.";
  }
}

/**
 * DEC-464 / DEC-468: r5-style in-page dialog for rename/create. Name only —
 * reason is optional on the server for these actions (DEC-373/378/468).
 * Wording PROVISIONAL.
 * @param {{
 *   title: string,
 *   body: string,
 *   nameLabel: string,
 *   nameValue?: string,
 *   confirmLabel: string,
 *   opener: HTMLElement,
 *   onConfirm: (name: string) => Promise<void> | void,
 * }} opts
 */
function openRoleFormDialog(opts) {
  document.getElementById("roles-grid-dialog")?.remove();
  const titleId = "roles-grid-dialog-title";
  const backdrop = h("div", { id: "roles-grid-dialog", className: "dialog-backdrop", role: "presentation" });
  const dialog = h("div", {
    className: "dialog roles-grid-dialog",
    role: "dialog",
    "aria-modal": "true",
    "aria-labelledby": titleId,
  });
  const title = h("h2", { id: titleId, text: opts.title });
  const body = h("p", { text: opts.body });
  // DEC-488: removed user-visible PROVISIONAL notice paragraph.

  const nameField = h("div", { className: "field" });
  const nameId = "roles-grid-dialog-name";
  const nameLabel = h("label", { className: "fl", htmlFor: nameId, text: opts.nameLabel });
  const nameInput = h("input", {
    id: nameId,
    className: "tx field__input",
    type: "text",
    maxlength: "100",
    "aria-required": "true",
    value: opts.nameValue || "",
  });
  nameInput.value = opts.nameValue || "";
  nameField.append(nameLabel, nameInput, h("p", {
    className: "fhint",
    text: "2–100 characters. Must be different from every other role name, ignoring capitals.",
  }));

  const err = h("p", { className: "ferr roles-grid-dialog__err", role: "alert" });
  err.hidden = true;

  const actions = h("div", { className: "dialog-actions dactions" });
  const cancel = h("button", { type: "button", className: "button button--secondary btn-secondary", text: "Cancel" });
  const confirm = document.createElement("button");
  confirm.type = "button";
  confirm.className = "button button--primary btn-primary";
  const press = document.createElement("span");
  press.className = "btn-primary__press";
  press.textContent = opts.confirmLabel;
  confirm.append(press);
  actions.append(cancel, confirm);

  dialog.append(title, body, nameField, err, actions);
  backdrop.append(dialog);
  document.body.append(backdrop);

  const previouslyFocused = opts.opener || document.activeElement;
  const close = () => {
    backdrop.remove();
    if (previouslyFocused && typeof previouslyFocused.focus === "function") previouslyFocused.focus();
  };
  cancel.addEventListener("click", close);
  backdrop.addEventListener("click", (ev) => { if (ev.target === backdrop) close(); });
  backdrop.addEventListener("keydown", (ev) => {
    if (ev.key === "Escape") { ev.preventDefault(); close(); }
  });
  confirm.addEventListener("click", async () => {
    const name = (nameInput.value || "").trim();
    if (name.length < 2 || name.length > 100) {
      err.hidden = false;
      err.textContent = "Enter a role name of 2 to 100 characters.";
      nameInput.focus();
      return;
    }
    // DEC-480: UI pre-check against loaded roles (case-insensitive); server remains authoritative.
    const excludeId = opts.excludeRoleId || null;
    const taken = Array.isArray(opts.existingRoles)
      ? opts.existingRoles.find((r) =>
          r && r.role_id !== excludeId
          && String(r.name || "").trim().toLowerCase() === name.toLowerCase())
      : null;
    if (taken) {
      err.hidden = false;
      err.textContent = roleNameTakenMessage(taken.name);
      nameInput.focus();
      return;
    }
    confirm.disabled = true;
    cancel.disabled = true;
    try {
      await opts.onConfirm(name);
      close();
    } catch (e) {
      err.hidden = false;
      err.textContent = (e && e.message) || "Request refused.";
      confirm.disabled = false;
      cancel.disabled = false;
    }
  });
  queueMicrotask(() => nameInput.focus());
}

/**
 * DEC-508: in-page confirm for role Activate / Deactivate (same markup, styles,
 * focus and keyboard behaviour). Replaces browser prompt() on Activate.
 * Activate still collects a 10–500 reason (DEC-407) and POSTs it; Deactivate
 * still POSTs reason "" (DEC-468 / DEC-378) — optional reason field only when
 * askReason is true.
 * @param {{
 *   title: string,
 *   body: string,
 *   confirmLabel: string,
 *   askReason?: boolean,
 *   confirmDanger?: boolean,
 *   opener: HTMLElement,
 *   onConfirm: (reason: string) => Promise<void> | void,
 * }} opts
 */
function openRoleActiveConfirmDialog(opts) {
  document.getElementById("roles-grid-dialog")?.remove();
  const titleId = "roles-grid-dialog-title";
  const backdrop = h("div", { id: "roles-grid-dialog", className: "dialog-backdrop", role: "presentation" });
  const dialog = h("div", {
    className: "dialog roles-grid-dialog",
    role: "dialog",
    "aria-modal": "true",
    "aria-labelledby": titleId,
  });
  const title = h("h2", { id: titleId, text: opts.title });
  const body = h("p", { text: opts.body });

  let reasonInput = null;
  let reasonField = null;
  if (opts.askReason) {
    reasonField = h("div", { className: "field" });
    const reasonId = "roles-grid-dialog-reason";
    const reasonLabel = h("label", { className: "fl", htmlFor: reasonId, text: "Reason *" });
    reasonInput = h("textarea", {
      id: reasonId,
      className: "tx field__input roles-grid__reason",
      rows: "2",
      maxlength: "500",
      "aria-required": "true",
    });
    reasonField.append(
      reasonLabel,
      reasonInput,
      h("p", { className: "fhint", text: "10–500 characters. Saved in the audit log." }),
    );
  }

  const err = h("p", { className: "ferr roles-grid-dialog__err", role: "alert" });
  err.id = "roles-grid-dialog-reason-err";
  err.hidden = true;

  const actions = h("div", { className: "dialog-actions dactions" });
  const cancel = h("button", { type: "button", className: "button button--secondary btn-secondary", text: "Cancel" });
  const confirm = document.createElement("button");
  confirm.type = "button";
  if (opts.confirmDanger) {
    confirm.className = "btn-danger";
    confirm.textContent = opts.confirmLabel;
  } else {
    confirm.className = "button button--primary btn-primary";
    const press = document.createElement("span");
    press.className = "btn-primary__press";
    press.textContent = opts.confirmLabel;
    confirm.append(press);
  }
  actions.append(cancel, confirm);

  if (reasonField) dialog.append(title, body, reasonField, err, actions);
  else dialog.append(title, body, err, actions);
  backdrop.append(dialog);
  document.body.append(backdrop);

  const previouslyFocused = opts.opener || document.activeElement;
  const close = () => {
    backdrop.remove();
    if (previouslyFocused && typeof previouslyFocused.focus === "function") previouslyFocused.focus();
  };
  cancel.addEventListener("click", close);
  backdrop.addEventListener("click", (ev) => { if (ev.target === backdrop) close(); });
  backdrop.addEventListener("keydown", (ev) => {
    if (ev.key === "Escape") { ev.preventDefault(); close(); }
  });
  confirm.addEventListener("click", async () => {
    let why = "";
    if (opts.askReason) {
      why = (reasonInput.value || "").trim();
      if (why.length < 10 || why.length > 500) {
        err.hidden = false;
        err.textContent = "Enter a reason of at least 10 characters.";
        reasonInput.setAttribute("aria-invalid", "true");
        const described = (reasonInput.getAttribute("aria-describedby") || "").split(/\s+/).filter(Boolean);
        if (!described.includes(err.id)) {
          reasonInput.setAttribute("aria-describedby", [...described, err.id].join(" "));
        }
        reasonInput.focus();
        return;
      }
      reasonInput.removeAttribute("aria-invalid");
    }
    confirm.disabled = true;
    cancel.disabled = true;
    try {
      await opts.onConfirm(why);
      close();
    } catch (e) {
      err.hidden = false;
      err.textContent = (e && e.message) || "Request refused.";
      confirm.disabled = false;
      cancel.disabled = false;
    }
  });
  queueMicrotask(() => {
    if (reasonInput) reasonInput.focus();
    else confirm.focus();
  });
}

/**
 * DEC-466 / DEC-374/405/434: r5 blocked dialog when deactivate returns has_holders.
 * Read-only holder list (name + places combined, sorted by name, scrolls after ~5).
 * No user-management link (DEC-374). Identifier = whatever role_holders returns today.
 * Strings PROVISIONAL. Rename never returns has_holders (Dec449RolePermission.sql:464-499).
 * @param {{
 *   roleName: string,
 *   holders: Array<{ name?: string, places?: string }>,
 *   opener: HTMLElement,
 * }} opts
 */
function openHasHoldersBlockedDialog(opts) {
  document.getElementById("roles-grid-dialog")?.remove();
  const titleId = "roles-grid-holders-title";
  const listId = "roles-grid-holders-list-label";
  const role = opts.roleName || "this role";
  const people = Array.isArray(opts.holders) ? opts.holders.slice() : [];
  // DEC-405: sorted by name (server already orders; re-sort for safety).
  people.sort((a, b) => String(a.name || "").localeCompare(String(b.name || ""), undefined, { sensitivity: "base" }));
  const n = people.length;

  const backdrop = h("div", { id: "roles-grid-dialog", className: "dialog-backdrop", role: "presentation" });
  const dialog = h("div", {
    className: "dialog roles-grid-dialog roles-grid-dialog--holders",
    role: "dialog",
    "aria-modal": "true",
    "aria-labelledby": titleId,
  });
  // PROVISIONAL wording (UX.md §1e has_holders / r5 deact-blocked).
  // DEC-507: "1 person" / "N people" (n>1). Zero holders do not open this dialog; panel 0-case stays "No one holds this role."
  const title = h("h2", { id: titleId, text: role + " can't be deactivated yet" });
  const countPhrase = n === 1 ? "1 person" : n + " people";
  const verb = n === 1 ? "has" : "have";
  const body = h("p", {
    text: countPhrase + ` still ${verb} this role. Move them to another role first, then deactivate it.`,
  });
  const listLabel = h("p", {
    id: listId,
    style: "margin:8px 0 4px;font-weight:600",
    text: "People with " + role,
  });
  const ul = h("ul", {
    className: "roles-grid-dialog__holders holders",
    "aria-labelledby": listId,
    tabindex: "0",
  });
  for (const person of people) {
    // Keep today's identifier (external_login.subject or user_id); no new name source.
    const label = (person.name || "") + (person.places ? " — " + person.places : "");
    ul.append(h("li", { text: label }));
  }
  // DEC-488: no design-note hint in the blocked dialog.
  const actions = h("div", { className: "dialog-actions dactions" });
  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "button button--primary btn-primary";
  const press = document.createElement("span");
  press.className = "btn-primary__press";
  press.textContent = "OK";
  closeBtn.append(press);
  actions.append(closeBtn);

  dialog.append(title, body, listLabel, ul, actions);
  backdrop.append(dialog);
  document.body.append(backdrop);

  const previouslyFocused = opts.opener || document.activeElement;
  const close = () => {
    backdrop.remove();
    if (previouslyFocused && typeof previouslyFocused.focus === "function") previouslyFocused.focus();
  };
  closeBtn.addEventListener("click", close);
  backdrop.addEventListener("click", (ev) => { if (ev.target === backdrop) close(); });
  backdrop.addEventListener("keydown", (ev) => {
    if (ev.key === "Escape") { ev.preventDefault(); close(); }
  });
  queueMicrotask(() => closeBtn.focus());
}

/**
 * @param {{ main: HTMLElement, api: (path: string, init?: RequestInit) => Promise<{status:number, body:any}>, setCrumbs: (parts: any[]) => void, denied: () => void }} opts
 */
export async function showRolesGrid(opts) {
  const { main, api, setCrumbs, denied } = opts;
  setCrumbs([{ label: "Roles & permissions" }]);
  main.replaceChildren(h("h1", { text: "Roles & permissions" }), h("p", { className: "muted", text: "Loading…" }));

  const list = await api("/api/roles");
  if (list.status === 403) return denied();
  if (list.status !== 200) {
    const retry = h("button", {
      type: "button",
      className: "button button--secondary btn-secondary roles-grid__retry",
      text: "Try again",
      onClick: () => { void showRolesGrid(opts); },
    });
    main.replaceChildren(
      h("h1", { text: "Roles & permissions" }),
      h("p", { className: "error-banner", text: "Couldn't load roles." }),
      retry,
    );
    return;
  }

  const roles = Array.isArray(list.body?.roles) ? list.body.roles : [];
  let selected = roles[0]?.role_id || "";
  let version = roles[0]?.version ?? 1;
  let heldByMe = !!roles[0]?.held_by_me;
  let fixed = !!roles[0]?.fixed;
  let active = roles[0]?.active !== false;
  let dirty = {};
  let screens = [];
  let holders = [];

  const root = h("div", { className: "roles-grid" });
  const tablist = h("div", { className: "roles-grid__tabs", role: "tablist", "aria-label": "Roles" });
  const panel = h("div", { className: "roles-grid__panel" });
  const status = h("p", { className: "roles-grid__status", "aria-live": "polite" });
  // New role sits beside the list of roles, not in the save bar.
  const head = h("div", { className: "roles-grid__head" });
  head.append(tablist);
  root.append(head, panel, status);
  main.replaceChildren(h("h1", { text: "Roles & permissions" }), root);

  function setStatus(msg, isError) {
    status.textContent = msg || "";
    status.className = "roles-grid__status" + (isError ? " roles-grid__status--err" : "");
  }

  /** DEC-465: plain refusal for the currently selected role; never passes through body.error. */
  function refusalFor(res) {
    const meta = roles.find((r) => r.role_id === selected);
    const body = res && res.body;
    return roleRefusalMessage(body && body.error, {
      roleName: meta?.name || selected || "this role",
      holderCount: meta?.holder_count ?? holders.length,
      existingName: body && body.existing_name,
    });
  }

  async function loadRole(id) {
    setStatus("Loading…");
    const got = await api("/api/roles/" + encodeURIComponent(id) + "/permissions");
    if (got.status === 403) return denied();
    if (got.status !== 200) {
      setStatus("");
      const metaFail = roles.find((r) => r.role_id === id);
      const roleLabel = metaFail?.name || id || "this role";
      const retry = h("button", {
        type: "button",
        className: "button button--secondary btn-secondary roles-grid__retry",
        text: "Try again",
        onClick: () => { void loadRole(id); },
      });
      panel.replaceChildren(
        h("p", { className: "error-banner", text: `Couldn't load ${roleLabel}.` }),
        retry,
      );
      return;
    }
    screens = Array.isArray(got.body?.screens) ? got.body.screens : [];
    holders = Array.isArray(got.body?.holders) ? got.body.holders : [];
    const meta = roles.find((r) => r.role_id === id);
    version = meta?.version ?? 1;
    heldByMe = !!meta?.held_by_me;
    fixed = !!meta?.fixed;
    active = meta?.active !== false;
    dirty = {};
    paintPanel();
    setStatus("");
  }

  function paintTabs() {
    tablist.replaceChildren();
    for (const r of roles) {
      const btn = h("button", {
        type: "button",
        role: "tab",
        className: "roles-grid__tab" + (r.role_id === selected ? " is-selected" : ""),
        "aria-selected": r.role_id === selected ? "true" : "false",
        text: r.name,
        onClick: () => {
          selected = r.role_id;
          paintTabs();
          loadRole(selected);
        },
      });
      tablist.append(btn);
    }
  }

  function paintPanel() {
    panel.replaceChildren();
    const meta = roles.find((r) => r.role_id === selected);
    const roleName = meta?.name || selected || "this role";
    const notes = h("div", { className: "roles-grid__notes" });
    if (fixed) {
      notes.append(h("p", {
        text: `${roleName} is a built-in role: you can set its access here, but it can't be renamed or deactivated.`,
      }));
    }
    if (heldByMe) {
      notes.append(h("p", {
        text: `You hold ${roleName}, so you can't change its access, rename it or deactivate it. Ask another Super Admin to remove it from you first.`,
      }));
    }
    if (!active) {
      notes.append(h("p", {
        text: `${roleName} is deactivated. It can't be given to anyone, and its screens below are read-only. Select Activate role to use it again; a reason is needed.`,
      }));
    }
    panel.append(notes);

    // DEC-469: r5 View / Edit / Delete columns; payload still { screen: level 0..3 }.
    const table = h("table", { className: "roles-grid__table" });
    const headRow = h("tr",
      h("th", { text: "Screen" }),
      ...PERM_COLS.map((c) => {
        const th = h("th", { className: "roles-grid__perm-h", scope: "col" });
        th.append(
          document.createTextNode(c.name + " "),
          h("span", { className: "roles-grid__perm-hint", text: c.hint }),
        );
        return th;
      }),
    );
    const thead = h("thead", headRow);
    const tbody = h("tbody");
    const readOnly = heldByMe || !active || selected === "super_admin";
    const saLocked = selected === "super_admin";
    for (const s of screens) {
      const cur = dirty[s.screen_key] != null ? dirty[s.screen_key] : s.level;
      const max = Number(s.max_level) || 0;
      // DEC-470: Catalog Edit/Delete hidden until Catalog writes ship. View stays.
      const catalogHideWrite = s.screen_key === "catalog";
      // DEC-720: Edit on Location options is Super Admin and Partner Admin only. The server
      // refuses it for any other role, so the grid does not offer it.
      const editPaOnly = s.screen_key === "location_options" && selected !== "partner_admin" && selected !== "super_admin";
      // Only Partner Admin and Client Admin look after users. The server refuses any other role.
      const usersAdminsOnly = s.screen_key === "users" && selected !== "partner_admin" && selected !== "client_admin" && selected !== "super_admin";
      // Fees, Dynamic pricing and Terminals: every role may view; only Partner Admin and Client Admin may be given more.
      const feesViewOnly = (s.screen_key === "fees" || s.screen_key === "dynamic_pricing" || s.screen_key === "terminals")
        && selected !== "partner_admin" && selected !== "client_admin" && selected !== "super_admin";
      if (usersAdminsOnly) {
        // One note across the three columns, not the same words three times.
        const td = h("td", { className: "roles-grid__perm", colSpan: PERM_COLS.length });
        td.append(h("span", { className: "roles-grid__na", text: "Partner Admin and Client Admin only" }));
        tbody.append(h("tr", h("td", { text: screenLabel(s.screen_key) }), td));
        continue;
      }
      const cells = PERM_COLS.map(({ col, name }) => {
        const td = h("td", { className: "roles-grid__perm" });
        if (catalogHideWrite && col >= 2) {
          td.append(h("span", {
            className: "roles-grid__na",
            text: "Not available yet",
          }));
          return td;
        }
        if (editPaOnly && col === 2) {
          td.append(h("span", {
            className: "roles-grid__na",
            text: "Partner Admin only",
          }));
          return td;
        }
        if (feesViewOnly && col >= 2) {
          // One note across Edit and Delete, not the same words twice.
          if (col === 3) return null;
          td.colSpan = 2;
          td.append(h("span", { className: "roles-grid__na", text: "Partner Admin and Client Admin only" }));
          return td;
        }
        if (col > max) {
          td.append(h("span", { className: "roles-grid__na", text: "Not applicable" }));
          return td;
        }
        const on = cur >= col;
        // DEC-471: View stays enabled when Edit/Delete are on. Only Edit is
        // "included" (disabled) under Delete. View never uses the included path.
        const included = col === 2 && on && cur > col;
        // DEC-470: Catalog stored 2/3 stays locked in the UI until Edit ships.
        const catalogFrozen = catalogHideWrite && Number(s.level) >= 2;
        const label = `${name} — ${screenLabel(s.screen_key)}`;
        const wrap = h("span", { className: "roles-grid__cellwrap" });
        const hit = h("label", { className: "roles-grid__cb-hit" });
        const cb = document.createElement("input");
        cb.type = "checkbox";
        cb.className = "roles-grid__cb"
          + (included ? " roles-grid__cb--incl" : "")
          + (saLocked || readOnly || catalogFrozen ? " roles-grid__cb--locked" : "");
        cb.checked = on;
        cb.disabled = readOnly || included || saLocked || catalogFrozen;
        cb.setAttribute("aria-label",
          included ? `${label}, included with ${LEVEL_LABELS[cur]}`
            : catalogFrozen ? `${label}, kept until Catalog Edit ships`
              : saLocked ? `${label}, locked`
                : label);
        if (!readOnly && !included && !saLocked && !catalogFrozen) {
          cb.addEventListener("change", () => {
            // Catalog View only: clamp dirty to 0..1 (DEC-470).
            let next = nextLevelFromTick(cur, col, cb.checked);
            if (catalogHideWrite || editPaOnly || feesViewOnly) next = Math.min(1, Math.max(0, next));
            dirty[s.screen_key] = next;
            paintPanel();
          });
        }
        hit.append(cb);
        wrap.append(hit);
        if (included) {
          wrap.append(h("span", {
            className: "roles-grid__cellnote",
            text: "With " + (LEVEL_LABELS[cur] || String(cur)),
          }));
        } else if (catalogFrozen) {
          wrap.append(h("span", {
            className: "roles-grid__cellnote",
            text: "Kept as stored",
          }));
        } else if (saLocked) {
          wrap.append(h("span", { className: "roles-grid__cellnote", text: "Locked" }));
        }
        td.append(wrap);
        return td;
      });
      tbody.append(h("tr", h("td", { text: screenLabel(s.screen_key) }), ...cells.filter(Boolean)));
    }
    table.append(thead, tbody);
    panel.append(table);

    const holdersBox = h("div", { className: "roles-grid__holders" });
    holdersBox.append(h("h2", { text: "People with this role" }));
    if (holders.length === 0) {
      holdersBox.append(h("p", { className: "muted", text: "No one holds this role." }));
    } else {
      const ul = h("ul", { className: "roles-grid__holder-list", tabindex: "0" });
      for (const person of holders) {
        ul.append(h("li", { text: person.name + " — " + person.places }));
      }
      holdersBox.append(ul);
    }
    panel.append(holdersBox);

    const bar = h("div", { className: "roles-grid__savebar" });
    // DEC-472 / UX-5 / UX-13: visible reason label (WCAG 3.3.2), not a placeholder.
    const reasonField = h("div", { className: "field roles-grid__reason-field" });
    const reasonId = "roles-grid-reason";
    const reasonLabel = h("label", {
      className: "fl roles-grid__reason-label",
      htmlFor: reasonId,
      text: "Reason *",
    });
    const reasonErrId = "roles-grid-reason-err";
    const reasonErr = h("p", {
      id: reasonErrId,
      className: "ferr roles-grid__reason-err",
      role: "alert",
      hidden: true,
    });
    const reason = h("textarea", {
      id: reasonId,
      className: "roles-grid__reason field__input",
      rows: "2",
      maxlength: "500",
      "aria-describedby": `${reasonErrId} roles-grid-reason-hint`,
      disabled: readOnly ? "" : null,
    });
    const reasonHint = h("p", {
      id: "roles-grid-reason-hint",
      className: "fhint",
      text: "10–500 characters. Saved in the audit log.",
    });
    reasonField.append(reasonLabel, reason, reasonHint, reasonErr);
    // DEC-462: Discard reverts unsaved level edits to last loaded values; sends nothing.
    const discard = h("button", {
      type: "button",
      className: "button button--secondary btn-secondary btn-discard",
      text: "Discard",
      disabled: readOnly ? "" : null,
      onClick: () => {
        dirty = {};
        paintPanel();
        setStatus("Discarded unsaved level edits.");
      },
    });
    // DEC-463: same structure as shell primaryControl (shell.js:277-284).
    // DEC-478: label is "Save changes" (supersedes DEC-463 label wording only).
    const save = document.createElement("button");
    save.type = "button";
    save.className = "button button--primary btn-primary";
    if (readOnly) save.disabled = true;
    const savePress = document.createElement("span");
    savePress.className = "btn-primary__press";
    savePress.textContent = "Save changes";
    save.append(savePress);
    save.addEventListener("click", async () => {
      const why = (reason.value || "").trim();
      if (why.length < 10 || why.length > 500) {
        const msg = "Enter a reason of at least 10 characters.";
        setStatus(msg, true);
        reasonErr.hidden = false;
        reasonErr.textContent = msg;
        reason.setAttribute("aria-invalid", "true");
        reason.focus();
        return;
      }
      reasonErr.hidden = true;
      reasonErr.textContent = "";
      reason.removeAttribute("aria-invalid");
      const levels = {};
      for (const s of screens) {
        // DEC-470: never side-effect Catalog 2/3 when Edit/Delete are hidden.
        if (s.screen_key === "catalog" && Number(s.level) >= 2) {
          levels.catalog = s.level;
          continue;
        }
        if (s.screen_key === "catalog") {
          const d = dirty.catalog != null ? dirty.catalog : s.level;
          levels.catalog = Math.min(1, Math.max(0, Number(d) || 0));
          continue;
        }
        levels[s.screen_key] = dirty[s.screen_key] != null ? dirty[s.screen_key] : s.level;
      }
      setStatus("Saving…");
      const res = await api("/api/roles/" + encodeURIComponent(selected) + "/permissions", {
        method: "PUT",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ version, reason: why, levels }),
      });
      if (res.status === 200) {
        if (meta) meta.version = res.body?.version ?? version + 1;
        version = res.body?.version ?? version + 1;
        dirty = {};
        setStatus("Saved.");
        await loadRole(selected);
      } else {
        setStatus(refusalFor(res), true);
      }
    });
    bar.append(reasonField, discard, save);

    if (!fixed) {
      // DEC-472 / UX-4: themed secondary pills.
      // DEC-478: labels Rename role / Deactivate role / Activate role (inactive → Activate role).
      const rename = h("button", {
        type: "button",
        className: "button button--secondary btn-secondary",
        text: "Rename role",
        disabled: heldByMe ? "" : null,
        onClick: () => {
          // DEC-464: in-page dialog (no window.prompt). Same rename payload as before.
          openRoleFormDialog({
            title: "Rename " + (meta?.name || "role"), // PROVISIONAL (UX.md §2 item 3)
            body: "The role keeps its screens and its people.", // PROVISIONAL
            nameLabel: "Role name *",
            nameValue: meta?.name || "",
            confirmLabel: "Save name",
            opener: rename,
            existingRoles: roles,
            excludeRoleId: selected,
            onConfirm: async (next) => {
              // DEC-468: rename needs no reason (DEC-373).
              const res = await api("/api/roles/" + encodeURIComponent(selected) + "/rename", {
                method: "POST",
                headers: { "content-type": "application/json" },
                body: JSON.stringify({ version, name: next, reason: "" }),
              });
              if (res.status === 200) {
                if (meta) { meta.name = next; meta.version = res.body?.version ?? version + 1; }
                version = res.body?.version ?? version + 1;
                paintTabs();
                setStatus("Renamed.");
              } else {
                throw new Error(refusalFor(res));
              }
            },
          });
        },
      });
      const toggle = h("button", {
        type: "button",
        className: "button button--secondary btn-secondary",
        text: active ? "Deactivate role" : "Activate role",
        disabled: heldByMe ? "" : null,
        onClick: () => {
          const turningOn = !active;
          // DEC-508: same in-page dialog for Activate and Deactivate (no prompt/confirm/alert).
          // Before: Activate sent reason from prompt(); Deactivate sent reason "".
          // After: Activate sends reason from the dialog; Deactivate still sends "".
          const rName = meta?.name || selected || "this role";
          // DEC-635: Activate body from approved r5 matrix.html activate-role (screens list + "No one has it yet.").
          const activateScreens = screens
            .map((s) => {
              const lvl = dirty[s.screen_key] != null ? dirty[s.screen_key] : s.level;
              return Number(lvl) > 0
                ? `${screenLabel(s.screen_key)} ${LEVEL_LABELS[lvl] || String(lvl)}`
                : null;
            })
            .filter(Boolean)
            .join(", ");
          openRoleActiveConfirmDialog({
            title: turningOn ? `Activate ${rName}?` : `Deactivate ${rName}?`,
            body: turningOn
              ? `${rName} can be given to people again. It comes back with the screens it had when it was deactivated: ${activateScreens}. No one has it yet.`
              : `No one has this role. After you deactivate it, it can't be given to anyone. It is kept in the audit history and is never deleted. You can bring it back later with Show deactivated roles.`,
            confirmLabel: turningOn ? "Activate role" : "Deactivate role",
            confirmDanger: !turningOn,
            askReason: turningOn, // DEC-407 Activate reason; DEC-468 Deactivate asks none
            opener: toggle,
            onConfirm: async (why) => {
              const res = await api("/api/roles/" + encodeURIComponent(selected) + "/active", {
                method: "POST",
                headers: { "content-type": "application/json" },
                body: JSON.stringify({ version, active: turningOn, reason: why }),
              });
              if (res.status === 200) {
                if (meta) { meta.active = turningOn; meta.version = res.body?.version ?? version + 1; }
                active = turningOn;
                version = res.body?.version ?? version + 1;
                paintPanel();
                setStatus(active ? "Activated." : "Deactivated.");
                return;
              }
              if (res.body && res.body.error === "has_holders") {
                // Confirm dialog closes on resolve; show holders dialog after.
                queueMicrotask(() => openHasHoldersBlockedDialog({
                  roleName: meta?.name || selected,
                  holders,
                  opener: toggle,
                }));
                return;
              }
              throw new Error(refusalFor(res));
            },
          });
        },
      });
      bar.append(rename, toggle);
    }

    panel.append(bar);
  }

  // DEC-472 / UX-4: themed secondary. DEC-478: label "+ New role".
  const create = h("button", {
    type: "button",
    className: "button button--secondary btn-secondary",
    text: "+ New role",
    onClick: () => {
      // DEC-464 / DEC-468: name-only dialog; create needs no reason.
      openRoleFormDialog({
        title: "New role", // PROVISIONAL (UX.md §2 item 3)
        body: "A new role starts with no access. You'll choose its screens next.", // PROVISIONAL
        nameLabel: "Role name *",
        confirmLabel: "Create role",
        opener: create,
        existingRoles: roles,
        excludeRoleId: null,
        onConfirm: async (name) => {
          const res = await api("/api/roles", {
            method: "POST",
            headers: { "content-type": "application/json" },
            body: JSON.stringify({ name, reason: "" }),
          });
          if (res.status === 201) {
            roles.push({
              role_id: res.body.role_id,
              kind: "custom",
              name,
              active: true,
              version: 1,
              holder_count: 0,
              held_by_me: false,
              fixed: false,
            });
            selected = res.body.role_id;
            paintTabs();
            await loadRole(selected);
            setStatus("Created.");
          } else {
            throw new Error(refusalFor(res));
          }
        },
      });
    },
  });
  head.append(create);

  paintTabs();
  if (selected) await loadRole(selected);
  else panel.replaceChildren(h("p", { text: "No roles." }));
}

/**
 * @param {{ main: HTMLElement, api: (path: string, init?: RequestInit) => Promise<{status:number, body:any}>, setCrumbs: (parts: any[]) => void, denied: () => void }} opts
 */
export async function showReleaseCheck(opts) {
  const { main, api, setCrumbs, denied } = opts;
  setCrumbs([{ label: "Release check" }]);

  /** DEC-481: reuse theme banner--error; Retry re-runs the same load. */
  const paintFailure = () => {
    const banner = h("div", {
      className: "banner banner--error",
      role: "alert",
      tabindex: "-1",
    });
    banner.append(
      h("span", { className: "banner__icon", "aria-hidden": "true", text: "!" }),
      h("div",
        h("span", { className: "banner__title", text: "Could not load findings." }),
      ),
    );
    const retry = h("button", {
      type: "button",
      className: "button button--secondary btn-secondary roles-grid__retry",
      text: "Retry",
      onClick: () => { void load(); },
    });
    main.replaceChildren(h("h1", { text: "Release check" }), banner, retry);
    if (typeof banner.focus === "function") banner.focus();
  };

  const paintSuccess = (findings) => {
    const wrap = h("div", { className: "release-check" });
    wrap.append(h("p", {
      text: findings.length
        ? "Each role stays listed until its rule break is fixed. Saves that leave a break are refused. No email."
        : "No release-check findings. Built-in levels look clean.",
    }));
    if (findings.length) {
      const ul = h("ul", { className: "release-check__list" });
      for (const f of findings) {
        const a = h("a", {
          href: "#/roles?role=" + encodeURIComponent(f.role_id),
          text: f.role_name + " — " + f.rule + ": " + f.detail,
        });
        ul.append(h("li", a));
      }
      wrap.append(ul);
    }
    // Reminders written by hand (open-items.mjs), under the findings the server works out.
    if (OPEN_ITEMS.length) {
      const sec = h("section", { className: "release-check__open", "aria-labelledby": "release-open-title" });
      sec.append(
        h("h2", { id: "release-open-title", text: "To settle before release" }),
        h("p", { className: "muted", text: "Noted for later. These are reminders, not checks: nothing here is tested by the server." }),
      );
      const ol = h("ul", { className: "release-check__open-list" });
      for (const item of OPEN_ITEMS) {
        ol.append(h("li",
          h("span", { className: "release-check__open-title", text: item.title }),
          h("span", { className: "release-check__open-detail", text: item.detail }),
          h("span", { className: "release-check__open-noted", text: "Noted " + item.noted }),
        ));
      }
      sec.append(ol);
      wrap.append(sec);
    }
    main.replaceChildren(h("h1", { text: "Release check" }), wrap);
  };

  const load = async () => {
    main.replaceChildren(h("h1", { text: "Release check" }), h("p", { className: "muted", text: "Loading…" }));
    const got = await api("/api/roles/release-check");
    if (got.status === 403) return denied();
    if (got.status !== 200) {
      paintFailure();
      return;
    }
    paintSuccess(Array.isArray(got.body?.findings) ? got.body.findings : []);
  };

  await load();
}
