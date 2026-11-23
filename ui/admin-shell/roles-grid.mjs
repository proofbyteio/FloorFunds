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
        setStatus((res.body && res.body.error) || "Save refused.", true);
      }
    });
    bar.append(reason, discard, save);

    if (!fixed) {
      const rename = h("button", {
        type: "button",
        className: "btn-secondary",
        text: "Rename",
        disabled: heldByMe ? "" : null,
        onClick: async () => {
          const next = prompt("New name (2–100 characters)", meta?.name || "");
          if (next == null) return;
          const why = prompt("Reason (10–500 characters)");
          if (why == null) return;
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
          } else setStatus((res.body && res.body.error) || "Rename refused.", true);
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
          } else setStatus((res.body && res.body.error) || "Change refused.", true);
        },
      });
      bar.append(rename, toggle);
    }

    const create = h("button", {
      type: "button",
      className: "btn-secondary",
      text: "New custom role",
      onClick: async () => {
        const name = prompt("Role name (2–100 characters)");
        if (name == null) return;
        const why = prompt("Reason (10–500 characters)");
        if (why == null) return;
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
        } else setStatus((res.body && res.body.error) || "Create refused.", true);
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
