// DEC-390 / DEC-417: Super Admin Roles & permissions grid (PROVISIONAL UX).
// No Assign roles page (HOLD DEC-454). Release check is a separate screen (DEC-432).

const LEVEL_LABELS = ["None", "View", "Edit", "Delete"];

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
  })[key] || key;
}

/**
 * DEC-465 / UX.md §1e: map every roles-grid refusal code to a plain message.
 * Never surface res.body.error raw. {Role}/{N} filled by the caller.
 * @param {string|undefined|null} code
 * @param {{ roleName?: string, holderCount?: number }} ctx
 */
export function roleRefusalMessage(code, ctx = {}) {
  const role = (ctx.roleName && String(ctx.roleName).trim()) || "this role";
  const n = Number.isFinite(ctx.holderCount) ? ctx.holderCount : 0;
  const key = (code == null ? "" : String(code)).trim();
  switch (key) {
    case "stronger_than_pa":
      return `Your changes weren't saved because they break a rule. ${role} would give more access than Partner Admin. Lower its levels, then save.`;
    case "deactivate_children":
      return "Your changes weren't saved because they break a rule. Partners or Clients have Delete, but Locations doesn't. Deactivating a partner also deactivates its clients and locations, so Delete there needs Delete on Locations too.";
    case "reason_length":
      return "Enter a reason of at least 10 characters.";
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
      return `${role} can't be deactivated yet. ${n} people still have this role. Move them to another role first, then deactivate it.`;
    case "role_inactive":
      return `${role} is deactivated. Activate it before changing its access.`;
    case "level_above_max":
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
 * DEC-464: r5-style in-page dialog (matrix.html dlg). Keeps name + reason fields
 * (same payload as the old prompt() flow). Wording PROVISIONAL.
 * @param {{
 *   title: string,
 *   body: string,
 *   nameLabel: string,
 *   nameValue?: string,
 *   confirmLabel: string,
 *   opener: HTMLElement,
 *   onConfirm: (name: string, reason: string) => Promise<void> | void,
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
  const provisional = h("p", {
    className: "fhint roles-grid-dialog__provisional",
    text: "PROVISIONAL wording — owner wording pending.",
  });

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
    text: "2–100 characters. Must be different from every other role name, ignoring capitals. (PROVISIONAL)",
  }));

  const reasonField = h("div", { className: "field" });
  const reasonId = "roles-grid-dialog-reason";
  const reasonLabel = h("label", { className: "fl", htmlFor: reasonId, text: "Reason *" });
  const reasonInput = h("textarea", {
    id: reasonId,
    className: "field__input",
    rows: "3",
    maxlength: "500",
    "aria-required": "true",
  });
  reasonField.append(reasonLabel, reasonInput, h("p", {
    className: "fhint",
    text: "10–500 characters. Saved in the audit log. (PROVISIONAL — reason kept; UX 'no reason' is not approved)",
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

  dialog.append(title, body, nameField, reasonField, err, actions, provisional);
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
    const reason = (reasonInput.value || "").trim();
    if (name.length < 2 || name.length > 100) {
      err.hidden = false;
      err.textContent = "Enter a role name of 2 to 100 characters.";
      nameInput.focus();
      return;
    }
    if (reason.length < 10 || reason.length > 500) {
      err.hidden = false;
      err.textContent = "Enter a reason of 10 to 500 characters.";
      reasonInput.focus();
      return;
    }
    confirm.disabled = true;
    cancel.disabled = true;
    try {
      await opts.onConfirm(name, reason);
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
  const title = h("h2", { id: titleId, text: role + " can't be deactivated yet" });
  const body = h("p", {
    text: n + " people still have this role. Move them to another role first, then deactivate it.",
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
  const hint = h("p", {
    className: "fhint",
    text: "Read-only list (DEC-374). A link to user management is added later; none exists yet. Name and place only, sorted by name, scrolls after about 5 (DEC-405/434). PROVISIONAL.",
  });
  const provisional = h("p", {
    className: "fhint roles-grid-dialog__provisional",
    text: "PROVISIONAL wording — owner wording pending.",
  });
  const actions = h("div", { className: "dialog-actions dactions" });
  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "button button--primary btn-primary";
  const press = document.createElement("span");
  press.className = "btn-primary__press";
  press.textContent = "OK";
  closeBtn.append(press);
  actions.append(closeBtn);

  dialog.append(title, body, listLabel, ul, hint, actions, provisional);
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
    main.replaceChildren(h("h1", { text: "Roles & permissions" }), h("p", { className: "error-banner", text: "Could not load roles." }));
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
  root.append(tablist, panel, status);
  main.replaceChildren(h("h1", { text: "Roles & permissions" }), root);

  function setStatus(msg, isError) {
    status.textContent = msg || "";
    status.className = "roles-grid__status" + (isError ? " roles-grid__status--err" : "");
  }

  /** DEC-465: plain refusal for the currently selected role; never passes through body.error. */
  function refusalFor(res) {
    const meta = roles.find((r) => r.role_id === selected);
    return roleRefusalMessage(res && res.body && res.body.error, {
      roleName: meta?.name || selected || "this role",
      holderCount: meta?.holder_count ?? holders.length,
    });
  }

  async function loadRole(id) {
    setStatus("Loading…");
    const got = await api("/api/roles/" + encodeURIComponent(id) + "/permissions");
    if (got.status === 403) return denied();
    if (got.status !== 200) {
      setStatus("Could not load role.", true);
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
    const notes = h("div", { className: "roles-grid__notes" });
    if (fixed) notes.append(h("p", { text: "Built-in role — name and active state are fixed." }));
    if (heldByMe) notes.append(h("p", { text: "You hold this role, so you can't edit its levels, rename, or deactivate it. Ask another Super Admin." }));
    if (!active) notes.append(h("p", { text: "This role is deactivated. The grid is read-only until activated." }));
    panel.append(notes);

    const table = h("table", { className: "roles-grid__table" });
    const thead = h("thead", h("tr", h("th", { text: "Screen" }), h("th", { text: "Level" })));
    const tbody = h("tbody");
    const readOnly = heldByMe || !active || selected === "super_admin";
    for (const s of screens) {
      const cur = dirty[s.screen_key] != null ? dirty[s.screen_key] : s.level;
      const sel = h("select", {
        "aria-label": screenLabel(s.screen_key) + " level",
        disabled: readOnly ? "" : null,
        onChange: (ev) => {
          dirty[s.screen_key] = Number(ev.target.value);
        },
      });
      for (let lv = 0; lv <= s.max_level; lv++) {
        const opt = h("option", { value: String(lv), text: LEVEL_LABELS[lv] || String(lv) });
        if (lv === cur) opt.selected = true;
        sel.append(opt);
      }
      tbody.append(h("tr", h("td", { text: screenLabel(s.screen_key) }), h("td", sel)));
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
    const reason = h("textarea", {
      className: "roles-grid__reason",
      rows: "2",
      maxlength: "500",
      placeholder: "Reason (10–500 characters)",
      "aria-label": "Reason for change",
      disabled: readOnly ? "" : null,
    });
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
    // DEC-463: same structure as shell primaryControl (shell.js:277-284); keep label "Save levels".
    const save = document.createElement("button");
    save.type = "button";
    save.className = "button button--primary btn-primary";
    if (readOnly) save.disabled = true;
    const savePress = document.createElement("span");
    savePress.className = "btn-primary__press";
    savePress.textContent = "Save levels";
    save.append(savePress);
    save.addEventListener("click", async () => {
      const why = (reason.value || "").trim();
      if (why.length < 10 || why.length > 500) {
        setStatus("Enter a reason of 10 to 500 characters.", true);
        reason.focus();
        return;
      }
      const levels = {};
      for (const s of screens) levels[s.screen_key] = dirty[s.screen_key] != null ? dirty[s.screen_key] : s.level;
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
    bar.append(reason, discard, save);

    if (!fixed) {
      const rename = h("button", {
        type: "button",
        className: "btn-secondary",
        text: "Rename",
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
            onConfirm: async (next, why) => {
              const res = await api("/api/roles/" + encodeURIComponent(selected) + "/rename", {
                method: "POST",
                headers: { "content-type": "application/json" },
                body: JSON.stringify({ version, name: next, reason: why }),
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
        className: "btn-secondary",
        text: active ? "Deactivate" : "Activate",
        disabled: heldByMe ? "" : null,
        onClick: async () => {
          const why = prompt("Reason (10–500 characters)");
          if (why == null) return;
          const res = await api("/api/roles/" + encodeURIComponent(selected) + "/active", {
            method: "POST",
            headers: { "content-type": "application/json" },
            body: JSON.stringify({ version, active: !active, reason: why }),
          });
          if (res.status === 200) {
            if (meta) { meta.active = !active; meta.version = res.body?.version ?? version + 1; }
            active = !active;
            version = res.body?.version ?? version + 1;
            paintPanel();
            setStatus(active ? "Activated." : "Deactivated.");
          } else if (res.body && res.body.error === "has_holders") {
            // DEC-466: blocked dialog replaces DEC-465 plain has_holders text.
            // Server: only set_role_active on deactivate (Dec449RolePermission.sql:534-541).
            openHasHoldersBlockedDialog({
              roleName: meta?.name || selected,
              holders,
              opener: toggle,
            });
          } else {
            setStatus(refusalFor(res), true);
          }
        },
      });
      bar.append(rename, toggle);
    }

    const create = h("button", {
      type: "button",
      className: "btn-secondary",
      text: "New custom role",
      onClick: () => {
        // DEC-464: in-page dialog (no window.prompt). Same create payload (name + reason).
        openRoleFormDialog({
          title: "New role", // PROVISIONAL (UX.md §2 item 3)
          body: "A new role starts with no access. You'll choose its screens next.", // PROVISIONAL
          nameLabel: "Role name *",
          confirmLabel: "Create role",
          opener: create,
          onConfirm: async (name, why) => {
            const res = await api("/api/roles", {
              method: "POST",
              headers: { "content-type": "application/json" },
              body: JSON.stringify({ name, reason: why }),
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
    bar.append(create);
    panel.append(bar);
  }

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
  main.replaceChildren(h("h1", { text: "Release check" }), h("p", { className: "muted", text: "Loading…" }));
  const got = await api("/api/roles/release-check");
  if (got.status === 403) return denied();
  if (got.status !== 200) {
    main.replaceChildren(h("h1", { text: "Release check" }), h("p", { className: "error-banner", text: "Could not load findings." }));
    return;
  }
  const findings = Array.isArray(got.body?.findings) ? got.body.findings : [];
  const wrap = h("div", { className: "release-check" });
  wrap.append(h("p", {
    text: findings.length
      ? "Each role stays listed until its rule break is fixed. Saves that leave a break are refused. No email."
      : "No release-check findings. Built-in DEC-371 levels look clean.",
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
  main.replaceChildren(h("h1", { text: "Release check" }), wrap);
}
